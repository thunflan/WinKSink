using System.Buffers.Binary;

namespace LumaDesk.Protocol;

/// <summary>
/// Empacotador UDP de ultra-baixa latência inspirado no Sunshine/Moonlight (porta :9003):
/// - Fragmenta cada quadro de vídeo em shards MTU-safe (1360 bytes).
/// - Agrupa até 8 data shards por bloco e gera 1 parity shard XOR (FEC ~12,5%),
///   permitindo ao Android recuperar qualquer pacote perdido no Wi-Fi sem retransmissão
///   e sem head-of-line blocking do TCP.
///
/// Cabeçalho fixo de 20 bytes (Big-Endian):
///   0..1  (UInt16): Magic 0x4C55 ('L', 'U')
///   2..5  (UInt32): FrameId (monotônico)
///   6..7  (UInt16): BlockIndex (0..N)
///   8     (UInt8) : ShardIndexInBlock (0..DataCount-1 = dado; DataCount = paridade XOR)
///   9     (UInt8) : DataCountInBlock (1..8)
///   10..11(UInt16): TotalDataShards (total de shards de dados do frame inteiro)
///   12    (UInt8) : Flags (bit0=KEYFRAME, bit1=HEVC, bit2=HAS_FEC)
///   13    (UInt8) : Reserved (0)
///   14..15(UInt16): PayloadLength (tamanho real de dados neste shard; em paridade = tamanho do bloco)
///   16..19(UInt32): PtsMs (timestamp em ms relativo)
/// </summary>
public static class LumaUdpFec
{
    public const ushort Magic = 0x4C55;
    public const int HeaderSize = 20;
    public const int DefaultUdpPort = 47998;
    public const int MaxShardPayload = 1360;
    public const int MaxBlockDataShards = 8;

    public const byte FlagKeyframe = 0x01;
    public const byte FlagHevc = 0x02;
    public const byte FlagHasFec = 0x04;

    /// <summary>
    /// Fragmenta um quadro completo em datagramas UDP prontos para envio,
    /// incluindo 1 shard de paridade XOR por bloco de até 8 shards de dados.
    /// </summary>
    public static List<byte[]> PacketizeFrame(
        uint frameId,
        ReadOnlySpan<byte> frameData,
        byte baseFlags,
        uint ptsMs,
        bool enableFec = true)
    {
        var packets = new List<byte[]>();
        if (frameData.IsEmpty) return packets;

        int totalDataShards = (frameData.Length + MaxShardPayload - 1) / MaxShardPayload;
        if (totalDataShards > ushort.MaxValue) return packets;

        byte flags = enableFec ? (byte)(baseFlags | FlagHasFec) : baseFlags;
        int blockIndex = 0;

        for (int shardBase = 0; shardBase < totalDataShards; shardBase += MaxBlockDataShards)
        {
            int dataCount = Math.Min(MaxBlockDataShards, totalDataShards - shardBase);
            int maxLenInBlock = 0;

            for (int i = 0; i < dataCount; i++)
            {
                int globalIdx = shardBase + i;
                int offset = globalIdx * MaxShardPayload;
                int len = Math.Min(MaxShardPayload, frameData.Length - offset);
                if (len > maxLenInBlock) maxLenInBlock = len;

                var pkt = new byte[HeaderSize + len];
                WriteHeader(pkt, frameId, (ushort)blockIndex, (byte)i, (byte)dataCount, (ushort)totalDataShards, flags, (ushort)len, ptsMs);
                frameData.Slice(offset, len).CopyTo(pkt.AsSpan(HeaderSize));
                packets.Add(pkt);
            }

            // Só gera paridade XOR se enableFec estiver ativo (mesmo para bloco de 1 shard, protege frames pequenos!)
            if (enableFec && maxLenInBlock > 0)
            {
                var parity = new byte[HeaderSize + maxLenInBlock];
                WriteHeader(parity, frameId, (ushort)blockIndex, (byte)dataCount, (byte)dataCount, (ushort)totalDataShards, flags, (ushort)maxLenInBlock, ptsMs);

                for (int i = 0; i < dataCount; i++)
                {
                    int globalIdx = shardBase + i;
                    int offset = globalIdx * MaxShardPayload;
                    int len = Math.Min(MaxShardPayload, frameData.Length - offset);
                    var slice = frameData.Slice(offset, len);
                    for (int b = 0; b < len; b++)
                    {
                        parity[HeaderSize + b] ^= slice[b];
                    }
                    // Também protege o tamanho real de cada shard embutindo XOR dos 2 bytes de comprimento?
                    // Nota: todos os shards exceto possivelmente o último do frame têm MaxShardPayload bytes;
                    // o último shard é tratado na reconstrução usando o tamanho real do parity quando block é final.
                }

                packets.Add(parity);
            }

            blockIndex++;
        }

        return packets;
    }

    public static void WriteHeader(
        Span<byte> dst,
        uint frameId,
        ushort blockIndex,
        byte shardIndexInBlock,
        byte dataCountInBlock,
        ushort totalDataShards,
        byte flags,
        ushort payloadLength,
        uint ptsMs)
    {
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(0, 2), Magic);
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(2, 4), frameId);
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(6, 2), blockIndex);
        dst[8] = shardIndexInBlock;
        dst[9] = dataCountInBlock;
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(10, 2), totalDataShards);
        dst[12] = flags;
        dst[13] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(dst.Slice(14, 2), payloadLength);
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(16, 4), ptsMs);
    }
}

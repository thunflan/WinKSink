using System.Buffers.Binary;
using System.Text;

namespace LumaDesk.Protocol;

/// <summary>
/// Protocolo binário LumaFrame v1 (TCP :9000, Big-Endian) compartilhado com o app Android.
/// Cabeçalho fixo de 16 bytes:
/// - 0..1  (UInt16 BE): Magic 0x4C4D ('L', 'M')
/// - 2     (UInt8)    : tipo do pacote (0x01..0x05)
/// - 3     (UInt8)    : flags (bit0=KEYFRAME, bit1=HEVC)
/// - 4..7  (Int32 BE) : payloadLength (0..8_388_608)
/// - 8..15 (Int64 BE) : ptsUs (microssegundos monotônicos)
/// </summary>
public static class LumaFrameProtocol
{
    public const ushort Magic = 0x4C4D;
    public const int HeaderSize = 16;
    public const int MaxPayloadBytes = 8 * 1024 * 1024;

    public const byte TypeStreamConfig = 0x01;
    public const byte TypeVideoConfig = 0x02;
    public const byte TypeVideoFrame = 0x03;
    public const byte TypeAudioPcm = 0x04;
    public const byte TypeHeartbeat = 0x05;
    public const byte TypeAuth = 0x09;

    public const byte FlagKeyframe = 0x01;
    public const byte FlagHevc = 0x02;

    // Padrão de portas estilo Sunshine (faixa alta sem conflito com 9000-9003)
    public const int DefaultMediaPort = 47989;
    public const int DefaultControlPort = 47999;
    public const int DefaultDiscoveryPort = 47997;

    public const string DiscoverRequest = "LUMADESK_DISCOVER_V1";
    public const string DiscoverResponsePrefix = "LUMADESK_HERE_V1";

    public static void WriteHeader(
        Span<byte> destination,
        byte type,
        byte flags,
        int payloadLength,
        long ptsUs)
    {
        if (destination.Length < HeaderSize)
            throw new ArgumentException($"Buffer de cabeçalho menor que {HeaderSize} bytes.", nameof(destination));
        if (payloadLength < 0 || payloadLength > MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payloadLength), $"Payload fora do limite: {payloadLength}");

        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(0, 2), Magic);
        destination[2] = type;
        destination[3] = flags;
        BinaryPrimitives.WriteInt32BigEndian(destination.Slice(4, 4), payloadLength);
        BinaryPrimitives.WriteInt64BigEndian(destination.Slice(8, 8), ptsUs);
    }

    public static byte[] BuildStreamConfigPayload(
        string codec,
        int width,
        int height,
        int fps,
        int audioRate = 48_000,
        int audioChannels = 2)
    {
        var line = $"{codec.ToLowerInvariant()}|{width}|{height}|{fps}|{audioRate}|{audioChannels}";
        return Encoding.UTF8.GetBytes(line);
    }
}

/// <summary>
/// Escritor thread-safe para o stream TCP :9000 garantindo que vídeo, áudio
/// e heartbeats nunca intercalem bytes no socket.
/// </summary>
public sealed class LumaFrameWriter
{
    private readonly Stream _stream;
    private readonly object _sync = new();
    private readonly byte[] _headerBuf = new byte[LumaFrameProtocol.HeaderSize];

    public LumaFrameWriter(Stream stream)
    {
        _stream = stream;
    }

    public void WriteFrame(byte type, byte flags, ReadOnlySpan<byte> payload, long ptsUs)
    {
        if (payload.Length > LumaFrameProtocol.MaxPayloadBytes) return;
        lock (_sync)
        {
            LumaFrameProtocol.WriteHeader(_headerBuf, type, flags, payload.Length, ptsUs);
            _stream.Write(_headerBuf, 0, LumaFrameProtocol.HeaderSize);
            if (!payload.IsEmpty)
            {
                _stream.Write(payload);
            }
            _stream.Flush();
        }
    }

    public void WriteStreamConfig(string codec, int width, int height, int fps, int audioRate = 48_000, int audioChannels = 2)
    {
        var payload = LumaFrameProtocol.BuildStreamConfigPayload(codec, width, height, fps, audioRate, audioChannels);
        var flags = string.Equals(codec, "hevc", StringComparison.OrdinalIgnoreCase)
            ? LumaFrameProtocol.FlagHevc
            : (byte)0;
        WriteFrame(LumaFrameProtocol.TypeStreamConfig, flags, payload, 0);
    }

    public void WriteHeartbeat(long ptsUs)
    {
        WriteFrame(LumaFrameProtocol.TypeHeartbeat, 0, ReadOnlySpan<byte>.Empty, ptsUs);
    }

    public void WriteAuthToken(string sessionToken)
    {
        var payload = Encoding.UTF8.GetBytes(sessionToken);
        WriteFrame(LumaFrameProtocol.TypeAuth, 0, payload, 0);
    }
}

/// <summary>
/// Analisa endereços manuais como "192.168.0.105", "192.168.0.105:9000" ou "tcp://10.0.0.5:9000".
/// </summary>
public static class HostPortParser
{
    public static bool TryParse(string? input, int defaultPort, out string host, out int port)
    {
        host = "";
        port = defaultPort;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var raw = input.Trim();
        if (raw.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase)) raw = raw[6..];
        else if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) raw = raw[7..];
        else if (raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) raw = raw[8..];

        var slashIdx = raw.IndexOf('/');
        if (slashIdx >= 0) raw = raw[..slashIdx];
        raw = raw.Trim();
        if (raw.Length == 0) return false;

        var colonIdx = raw.LastIndexOf(':');
        if (colonIdx > 0 && raw.IndexOf(':') == colonIdx)
        {
            var h = raw[..colonIdx].Trim();
            var pStr = raw[(colonIdx + 1)..].Trim();
            if (h.Length == 0 || !int.TryParse(pStr, out var parsedPort) || parsedPort is < 1 or > 65534)
                return false;
            host = h;
            port = parsedPort;
            return true;
        }

        host = raw;
        port = defaultPort;
        return true;
    }
}

using System.Buffers.Binary;
using System.Text;
using LumaDesk.Protocol;
using Xunit;

namespace LumaDesk.Tests;

public class ProtocolTests
{
    [Fact]
    public void HeaderSerialization_MatchesBigEndianWireSpec()
    {
        var header = new byte[LumaFrameProtocol.HeaderSize];
        LumaFrameProtocol.WriteHeader(
            header,
            LumaFrameProtocol.TypeVideoFrame,
            LumaFrameProtocol.FlagKeyframe | LumaFrameProtocol.FlagHevc,
            123456,
            9876543210L);

        Assert.Equal(0x4C, header[0]);
        Assert.Equal(0x4D, header[1]);
        Assert.Equal(0x03, header[2]);
        Assert.Equal(0x03, header[3]);
        Assert.Equal(123456, BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4)));
        Assert.Equal(9876543210L, BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8, 8)));
    }

    [Fact]
    public void StreamConfig_FormatsExpectedPipeString()
    {
        var bytes = LumaFrameProtocol.BuildStreamConfigPayload("HEVC", 1920, 1080, 60, 48000, 2);
        Assert.Equal("hevc|1920|1080|60|48000|2", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void WriteHeader_ThrowsOnOversizedPayload()
    {
        var header = new byte[LumaFrameProtocol.HeaderSize];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LumaFrameProtocol.WriteHeader(header, LumaFrameProtocol.TypeVideoFrame, 0, LumaFrameProtocol.MaxPayloadBytes + 1, 0));
    }

    [Fact]
    public void AnnexBSplitter_Avc_SplitsAcrossTinyChunksAndExtractsParams()
    {
        byte[] sps = [0x67, 0x42, 0x00, 0x1F];
        byte[] pps = [0x68, 0xCE, 0x3C];
        byte[] idr = [0x65, 0x88, 0x01, 0x02];
        byte[] p1 = [0x41, 0x9A, 0x03];
        byte[] p1Slice2 = [0x41, 0x0A, 0x04]; // first_mb_in_slice=0? MSB=0 -> same AU!
        byte[] p2 = [0x41, 0x9B, 0x05];

        var raw = ConcatWithStartCodes(sps, pps, idr, p1, p1Slice2, p2);
        var splitter = new AnnexBSplitter(VideoCodec.Avc);
        var aus = new List<AccessUnit>();

        for (int i = 0; i < raw.Length; i += 3)
        {
            int len = Math.Min(3, raw.Length - i);
            splitter.Push(raw.AsSpan(i, len), aus);
        }

        Assert.Equal(2, aus.Count);
        Assert.True(aus[0].IsKeyframe);
        Assert.Equal(ConcatWithStartCodes(sps, pps), aus[0].Config);
        Assert.Equal(ConcatWithStartCodes(idr), aus[0].Data);

        Assert.False(aus[1].IsKeyframe);
        Assert.Empty(aus[1].Config);
        Assert.Equal(ConcatWithStartCodes(p1, p1Slice2), aus[1].Data);

        splitter.FlushPending(aus);
        Assert.Equal(3, aus.Count);
        Assert.False(aus[2].IsKeyframe);
        Assert.Equal(ConcatWithStartCodes(p2), aus[2].Data);
    }

    [Fact]
    public void AnnexBSplitter_Hevc_ExtractsVpsSpsPpsAndDetectsIdr()
    {
        byte[] vps = [0x40, 0x01, 0x0C]; // type 32
        byte[] sps = [0x42, 0x01, 0x01]; // type 33
        byte[] pps = [0x44, 0x01, 0xC1]; // type 34
        byte[] idr = [0x26, 0x01, 0xAF, 0x01]; // type 19 (IDR_W_RADL), first_slice_segment_in_pic_flag=1
        byte[] trail = [0x02, 0x01, 0xD0, 0x02]; // type 1 (TRAIL_R), MSB byte2=1

        var raw = ConcatWithStartCodes(vps, sps, pps, idr, trail);
        var splitter = new AnnexBSplitter(VideoCodec.Hevc);
        var aus = new List<AccessUnit>();
        splitter.Push(raw, aus);
        splitter.FlushPending(aus);

        Assert.Equal(2, aus.Count);
        Assert.True(aus[0].IsKeyframe);
        Assert.Equal(ConcatWithStartCodes(vps, sps, pps), aus[0].Config);
        Assert.Equal(ConcatWithStartCodes(idr), aus[0].Data);
        Assert.False(aus[1].IsKeyframe);
        Assert.Equal(ConcatWithStartCodes(trail), aus[1].Data);
    }

    [Fact]
    public void LumaFrameWriter_WritesValidFramedPackets()
    {
        using var ms = new MemoryStream();
        var writer = new LumaFrameWriter(ms);
        writer.WriteStreamConfig("h264", 1920, 1080, 60);
        writer.WriteHeartbeat(42);

        var bytes = ms.ToArray();
        Assert.Equal(0x4C, bytes[0]);
        Assert.Equal(0x4D, bytes[1]);
        Assert.Equal(LumaFrameProtocol.TypeStreamConfig, bytes[2]);
        int cfgLen = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4, 4));
        Assert.Equal("h264|1920|1080|60|48000|2", Encoding.UTF8.GetString(bytes, 16, cfgLen));

        int hbOffset = 16 + cfgLen;
        Assert.Equal(LumaFrameProtocol.TypeHeartbeat, bytes[hbOffset + 2]);
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(hbOffset + 4, 4)));
        Assert.Equal(42L, BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(hbOffset + 8, 8)));
    }

    [Theory]
    [InlineData("192.168.0.105:9000", 9000, true, "192.168.0.105", 9000)]
    [InlineData("192.168.0.105:9123", 9000, true, "192.168.0.105", 9123)]
    [InlineData("192.168.0.105", 9000, true, "192.168.0.105", 9000)]
    [InlineData("  tcp://10.0.0.5:9000  ", 9000, true, "10.0.0.5", 9000)]
    [InlineData("http://192.168.42.129:9000/", 9000, true, "192.168.42.129", 9000)]
    [InlineData("", 9000, false, "", 9000)]
    [InlineData("   ", 9000, false, "", 9000)]
    [InlineData("192.168.0.105:99999", 9000, false, "", 9000)]
    public void HostPortParser_ParsesManualAddresses(
        string input,
        int defaultPort,
        bool expectedOk,
        string expectedHost,
        int expectedPort)
    {
        var ok = HostPortParser.TryParse(input, defaultPort, out var host, out var port);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedHost, host);
            Assert.Equal(expectedPort, port);
        }
    }

    [Fact]
    public void LumaUdpFec_PacketizesMultiBlockAndRecoversLostDataShardWithXorParity()
    {
        // 10 shards: bloco 0 com 8 shards (8*1360) + bloco 1 com 2 shards (1360 + 500)
        int totalLen = 9 * LumaUdpFec.MaxShardPayload + 500;
        var frame = new byte[totalLen];
        for (int i = 0; i < frame.Length; i++) frame[i] = (byte)((i * 31 + 7) & 0xFF);

        var packets = LumaUdpFec.PacketizeFrame(
            frameId: 42,
            frameData: frame,
            baseFlags: LumaUdpFec.FlagKeyframe | LumaUdpFec.FlagHevc,
            ptsMs: 12345,
            enableFec: true);

        // Bloco 0: 8 dados + 1 paridade = 9; Bloco 1: 2 dados + 1 paridade = 3 -> 12 pacotes
        Assert.Equal(12, packets.Count);

        // Verifica cabeçalho Big-Endian do primeiro pacote
        var first = packets[0];
        Assert.Equal(LumaUdpFec.Magic, BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(0, 2)));
        Assert.Equal(42u, BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(2, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(6, 2)));
        Assert.Equal(0, first[8]);
        Assert.Equal(8, first[9]);
        Assert.Equal(10, BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(10, 2)));
        Assert.Equal((byte)(LumaUdpFec.FlagKeyframe | LumaUdpFec.FlagHevc | LumaUdpFec.FlagHasFec), first[12]);
        Assert.Equal(LumaUdpFec.MaxShardPayload, BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(14, 2)));
        Assert.Equal(12345u, BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(16, 4)));

        // Simula perda do shard 3 no bloco 0 e recupera via XOR com a paridade (packets[8])
        var parityBlock0 = packets[8];
        Assert.Equal(8, parityBlock0[8]); // shardIndex == dataCount => parity
        var recovered = parityBlock0.AsSpan(LumaUdpFec.HeaderSize).ToArray();
        for (int i = 0; i < 8; i++)
        {
            if (i == 3) continue;
            var shardPayload = packets[i].AsSpan(LumaUdpFec.HeaderSize);
            for (int b = 0; b < shardPayload.Length; b++)
                recovered[b] ^= shardPayload[b];
        }

        var expectedShard3 = frame.AsSpan(3 * LumaUdpFec.MaxShardPayload, LumaUdpFec.MaxShardPayload).ToArray();
        Assert.Equal(expectedShard3, recovered);
    }

    [Fact]
    public void LumaAuth_PairAndReconnect_SucceedsAndRejectsWrongPin()
    {
        var tabletId = "aabbccdd11223344";
        var clientId = "9988776655443322";
        var serverNonce = LumaDesk.Security.LumaAuth.GenerateRandomHex(16);
        var clientNonce = LumaDesk.Security.LumaAuth.GenerateRandomHex(16);

        var pinKeyOk = LumaDesk.Security.LumaAuth.DerivePinKey("482 915", tabletId, serverNonce);
        var pinKeyServer = LumaDesk.Security.LumaAuth.DerivePinKey("482915", tabletId, serverNonce);
        var pinKeyBad = LumaDesk.Security.LumaAuth.DerivePinKey("000000", tabletId, serverNonce);

        var proofClient = LumaDesk.Security.LumaAuth.ComputePairProof(pinKeyOk, clientId, clientNonce);
        var proofServer = LumaDesk.Security.LumaAuth.ComputePairProof(pinKeyServer, clientId, clientNonce);
        var proofBad = LumaDesk.Security.LumaAuth.ComputePairProof(pinKeyBad, clientId, clientNonce);

        Assert.True(LumaDesk.Security.LumaAuth.FixedTimeEqualsHex(proofClient, proofServer));
        Assert.False(LumaDesk.Security.LumaAuth.FixedTimeEqualsHex(proofClient, proofBad));

        var secretClient = LumaDesk.Security.LumaAuth.DeriveSharedSecretHex(pinKeyOk, clientId, tabletId, serverNonce, clientNonce);
        var secretServer = LumaDesk.Security.LumaAuth.DeriveSharedSecretHex(pinKeyServer, clientId, tabletId, serverNonce, clientNonce);
        Assert.Equal(secretClient, secretServer);

        var nextNonce = LumaDesk.Security.LumaAuth.GenerateRandomHex(16);
        var authClient = LumaDesk.Security.LumaAuth.ComputeAuthProof(secretClient, clientId, tabletId, nextNonce);
        var authServer = LumaDesk.Security.LumaAuth.ComputeAuthProof(secretServer, clientId, tabletId, nextNonce);
        Assert.True(LumaDesk.Security.LumaAuth.FixedTimeEqualsHex(authClient, authServer));
    }

    private static byte[] ConcatWithStartCodes(params byte[][] nals)
    {
        using var ms = new MemoryStream();
        foreach (var nal in nals)
        {
            ms.Write([0, 0, 0, 1]);
            ms.Write(nal);
        }
        return ms.ToArray();
    }
}

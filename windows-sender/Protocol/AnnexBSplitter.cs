namespace LumaDesk.Protocol;

public enum VideoCodec
{
    Avc,
    Hevc
}

public sealed class AccessUnit
{
    /// <summary>Parameter sets (SPS/PPS ou VPS/SPS/PPS) com start codes de 4 bytes.</summary>
    public byte[] Config { get; init; } = [];

    /// <summary>Demais NALs do quadro (SEI + fatias VCL) com start codes de 4 bytes.</summary>
    public byte[] Data { get; init; } = [];

    /// <summary>Verdadeiro se contiver um quadro IDR/IRAP.</summary>
    public bool IsKeyframe { get; init; }
}

/// <summary>
/// Divide um stream contínuo H.264/HEVC Annex-B (saída do FFmpeg) em Access Units completas
/// (um quadro inteiro por unidade), separando parameter sets para CODEC_CONFIG no Android.
/// </summary>
public sealed class AnnexBSplitter
{
    private static readonly byte[] StartCode = [0, 0, 0, 1];

    private readonly VideoCodec _codec;
    private readonly List<byte> _buf = new(256 * 1024);
    private int _scLen;
    private bool _headerDone;

    private readonly MemoryStream _curConfig = new(256);
    private readonly MemoryStream _curData = new(128 * 1024);
    private bool _curIsKeyframe;
    private bool _curHasVcl;

    public AnnexBSplitter(VideoCodec codec)
    {
        _codec = codec;
    }

    public void Push(ReadOnlySpan<byte> bytes, List<AccessUnit> output)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            _buf.Add(bytes[i]);
        }

        if (_scLen == 0)
        {
            var found = FindStartCode(_buf, 0);
            if (found is { } s)
            {
                if (s.Index > 0) _buf.RemoveRange(0, s.Index);
                _scLen = s.Length;
                _headerDone = false;
            }
            else
            {
                int keep = Math.Min(_buf.Count, 3);
                int cut = _buf.Count - keep;
                if (cut > 0) _buf.RemoveRange(0, cut);
                return;
            }
        }

        while (true)
        {
            if (!_headerDone)
            {
                if (_buf.Count < _scLen + 3) return;
                byte b0 = _buf[_scLen];
                byte b1 = _buf[_scLen + 1];
                byte b2 = _buf[_scLen + 2];
                CheckBoundary(b0, b1, b2, output);
                _headerDone = true;
            }

            var next = FindStartCode(_buf, _scLen);
            if (next is { } n)
            {
                int nalLen = n.Index - _scLen;
                if (nalLen > 0)
                {
                    AddNal(_scLen, nalLen);
                }
                _buf.RemoveRange(0, n.Index);
                _scLen = n.Length;
                _headerDone = false;
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>
    /// Emite imediatamente o quadro pendente quando o pipe do FFmpeg fica ocioso por alguns ms
    /// (elimina atraso de 1 quadro em telas estáticas).
    /// </summary>
    public void FlushPending(List<AccessUnit> output)
    {
        if (_scLen > 0 && _buf.Count > _scLen)
        {
            if (!_headerDone)
            {
                byte b0 = _buf[_scLen];
                byte b1 = _buf.Count > _scLen + 1 ? _buf[_scLen + 1] : (byte)0;
                byte b2 = _buf.Count > _scLen + 2 ? _buf[_scLen + 2] : (byte)0;
                CheckBoundary(b0, b1, b2, output);
            }
            AddNal(_scLen, _buf.Count - _scLen);
            _buf.Clear();
            _scLen = 0;
            _headerDone = false;
        }

        if (_curHasVcl)
        {
            EmitCurrent(output);
        }
    }

    private void CheckBoundary(byte b0, byte b1, byte b2, List<AccessUnit> output)
    {
        var info = Classify(_codec, b0, b1, b2);
        if (_curHasVcl && ((info.Vcl && info.FirstSlice) || info.StartsAu))
        {
            EmitCurrent(output);
        }
    }

    private void AddNal(int start, int length)
    {
        int end = start + length;
        while (end > start && _buf[end - 1] == 0)
        {
            end--;
        }
        int trimmedLen = end - start;
        if (trimmedLen <= 0) return;

        byte b0 = _buf[start];
        byte b1 = trimmedLen > 1 ? _buf[start + 1] : (byte)0;
        byte b2 = trimmedLen > 2 ? _buf[start + 2] : (byte)0;
        var info = Classify(_codec, b0, b1, b2);

        var target = info.ParamSet ? _curConfig : _curData;
        target.Write(StartCode, 0, StartCode.Length);
        for (int i = start; i < end; i++)
        {
            target.WriteByte(_buf[i]);
        }

        _curIsKeyframe |= info.Key;
        _curHasVcl |= info.Vcl;
    }

    private void EmitCurrent(List<AccessUnit> output)
    {
        output.Add(new AccessUnit
        {
            Config = _curConfig.Length > 0 ? _curConfig.ToArray() : [],
            Data = _curData.Length > 0 ? _curData.ToArray() : [],
            IsKeyframe = _curIsKeyframe
        });
        _curConfig.SetLength(0);
        _curData.SetLength(0);
        _curIsKeyframe = false;
        _curHasVcl = false;
    }

    private readonly record struct StartCodeHit(int Index, int Length);
    private readonly record struct NalInfo(bool Vcl, bool FirstSlice, bool StartsAu, bool ParamSet, bool Key);

    private static NalInfo Classify(VideoCodec codec, byte b0, byte b1, byte b2)
    {
        if (codec == VideoCodec.Avc)
        {
            int t = b0 & 0x1F;
            bool vcl = t is >= 1 and <= 5;
            return new NalInfo(
                Vcl: vcl,
                FirstSlice: vcl && (b1 & 0x80) != 0,
                StartsAu: t is (>= 6 and <= 9) or (>= 14 and <= 18),
                ParamSet: t is 7 or 8,
                Key: t == 5
            );
        }
        else
        {
            int t = (b0 >> 1) & 0x3F;
            bool vcl = t <= 31;
            return new NalInfo(
                Vcl: vcl,
                FirstSlice: vcl && (b2 & 0x80) != 0,
                StartsAu: t is (>= 32 and <= 35) or 39 or (>= 41 and <= 44) or (>= 48 and <= 55),
                ParamSet: t is >= 32 and <= 34,
                Key: t is >= 16 and <= 21
            );
        }
    }

    private static StartCodeHit? FindStartCode(List<byte> buf, int from)
    {
        int i = from;
        int count = buf.Count;
        while (i + 3 <= count)
        {
            if (buf[i + 2] > 1)
            {
                i += 3;
                continue;
            }
            if (buf[i] == 0 && buf[i + 1] == 0 && buf[i + 2] == 1)
            {
                if (i > from && buf[i - 1] == 0)
                {
                    return new StartCodeHit(i - 1, 4);
                }
                return new StartCodeHit(i, 3);
            }
            i++;
        }
        return null;
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.Threading.Channels;
using LumaDesk.Protocol;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LumaDesk.Audio;

public sealed record AudioDeviceOption(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Captura áudio de qualquer saída de renderização do Windows via WASAPI Loopback
/// (100% Zero-ADM, sem VB-CABLE) e envia PCM 48kHz estéreo 16-bit LE pelo LumaFrameWriter.
/// </summary>
public sealed class WasapiAudioStreamer : IDisposable
{
    private const int TargetSampleRate = 48_000;
    private const int TargetChannels = 2;

    private WasapiLoopbackCapture? _capture;
    private Channel<byte[]>? _channel;
    private CancellationTokenSource? _cts;
    private Task? _senderTask;
    private double _resamplePhase;

    public bool IsRunning => _capture != null;

    public static List<AudioDeviceOption> ListRenderDevices()
    {
        var result = new List<AudioDeviceOption> { new("", "Saída padrão do Windows") };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            foreach (var d in devices)
            {
                using (d)
                {
                    result.Add(new AudioDeviceOption(d.ID, d.FriendlyName));
                }
            }
        }
        catch { }
        return result;
    }

    public void Start(LumaFrameWriter writer, string? deviceId, Action<string> log)
    {
        Stop();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? device = null;
            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                try { device = enumerator.GetDevice(deviceId); } catch { }
            }
            device ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            var capture = new WasapiLoopbackCapture(device);
            var srcFormat = capture.WaveFormat;
            _resamplePhase = 0;

            var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(6)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
            var cts = new CancellationTokenSource();
            var startTicks = Stopwatch.GetTimestamp();

            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                var pcm = ConvertTo48kStereo16(e.Buffer, e.BytesRecorded, srcFormat);
                if (pcm.Length > 0)
                {
                    channel.Writer.TryWrite(pcm);
                }
            };

            capture.RecordingStopped += (_, _) =>
            {
                channel.Writer.TryComplete();
            };

            _capture = capture;
            _channel = channel;
            _cts = cts;

            _senderTask = Task.Run(async () =>
            {
                try
                {
                    await foreach (var chunk in channel.Reader.ReadAllAsync(cts.Token))
                    {
                        var ptsUs = (Stopwatch.GetTimestamp() - startTicks) * 1_000_000L / Stopwatch.Frequency;
                        writer.WriteFrame(LumaFrameProtocol.TypeAudioPcm, 0, chunk, ptsUs);
                    }
                }
                catch { }
            }, cts.Token);

            capture.StartRecording();
            log($"Áudio WASAPI ativo: {device.FriendlyName} ({srcFormat.SampleRate}Hz → 48kHz estéreo)");
            device.Dispose();
        }
        catch (Exception ex)
        {
            log($"Áudio WASAPI indisponível: {ex.Message}");
            Stop();
        }
    }

    private byte[] ConvertTo48kStereo16(byte[] buffer, int bytesRecorded, WaveFormat fmt)
    {
        int bytesPerSample = Math.Max(1, fmt.BitsPerSample / 8);
        int channels = Math.Max(1, fmt.Channels);
        int frameBytes = bytesPerSample * channels;
        int srcFrames = bytesRecorded / frameBytes;
        if (srcFrames <= 0) return [];

        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (fmt is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));

        double step = (double)fmt.SampleRate / TargetSampleRate;
        int estOutFrames = Math.Max(1, (int)Math.Ceiling(srcFrames / step) + 1);
        var outBuf = new byte[estOutFrames * TargetChannels * 2];
        int outFrames = 0;

        double phase = _resamplePhase;
        while (phase < srcFrames && outFrames < estOutFrames)
        {
            int idx = (int)phase;
            int offset = idx * frameBytes;
            float l = ReadSample(buffer, offset, bytesPerSample, isFloat);
            float r = channels >= 2 ? ReadSample(buffer, offset + bytesPerSample, bytesPerSample, isFloat) : l;

            short sl = (short)Math.Clamp((int)Math.Round(l * 32767f), short.MinValue, short.MaxValue);
            short sr = (short)Math.Clamp((int)Math.Round(r * 32767f), short.MinValue, short.MaxValue);
            int dst = outFrames * 4;
            BinaryPrimitives.WriteInt16LittleEndian(outBuf.AsSpan(dst, 2), sl);
            BinaryPrimitives.WriteInt16LittleEndian(outBuf.AsSpan(dst + 2, 2), sr);
            outFrames++;
            phase += step;
        }
        _resamplePhase = phase - srcFrames;
        if (_resamplePhase < 0) _resamplePhase = 0;

        int exactBytes = outFrames * 4;
        return exactBytes == outBuf.Length ? outBuf : outBuf.AsSpan(0, exactBytes).ToArray();
    }

    private static float ReadSample(byte[] buf, int offset, int bytesPerSample, bool isFloat)
    {
        if (offset + bytesPerSample > buf.Length) return 0f;
        if (isFloat && bytesPerSample == 4)
        {
            return Math.Clamp(BinaryPrimitives.ReadSingleLittleEndian(buf.AsSpan(offset, 4)), -1f, 1f);
        }
        if (bytesPerSample == 2)
        {
            return BinaryPrimitives.ReadInt16LittleEndian(buf.AsSpan(offset, 2)) / 32768f;
        }
        if (bytesPerSample == 3)
        {
            int v = buf[offset] | (buf[offset + 1] << 8) | ((sbyte)buf[offset + 2] << 16);
            return v / 8388608f;
        }
        if (bytesPerSample == 4)
        {
            return BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(offset, 4)) / 2147483648f;
        }
        return 0f;
    }

    public void Stop()
    {
        var cap = _capture;
        _capture = null;
        var cts = _cts;
        _cts = null;
        var ch = _channel;
        _channel = null;

        try { cts?.Cancel(); } catch { }
        try { ch?.Writer.TryComplete(); } catch { }
        try { cap?.StopRecording(); } catch { }
        try { cap?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
        _senderTask = null;
    }

    public void Dispose() => Stop();
}

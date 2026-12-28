using System.Diagnostics;
using System.Net.Sockets;
using LumaDesk.Desktop.Config;
using LumaDesk.Desktop.Display;
using LumaDesk.Protocol;

namespace LumaDesk.Desktop.Streaming;

/// <summary>
/// Captura de tela e codificação de hardware/software via FFmpeg para Linux e macOS:
/// - macOS: avfoundation + h264_videotoolbox / hevc_videotoolbox (Apple Silicon & Intel)
/// - Linux: x11grab + h264_nvenc / h264_qsv / libx264 ultrafast zerolatency
/// </summary>
public sealed class DesktopFfmpegRunner
{
    private readonly object _procLock = new();
    private Process? _activeProcess;

    public string ActiveEncoderLabel { get; private set; } = "—";

    public static string? FindFfmpeg()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        if (File.Exists(local)) return local;

        string[] commonPaths = ["/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/usr/bin/ffmpeg"];
        foreach (var p in commonPaths)
        {
            if (File.Exists(p)) return p;
        }

        var envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in envPath.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir.Trim(), "ffmpeg");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public void KillActive()
    {
        lock (_procLock)
        {
            try
            {
                if (_activeProcess is { HasExited: false })
                    _activeProcess.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }

    public async Task<bool> RunAsync(
        string ffmpegPath,
        DesktopMonitor monitor,
        DesktopSettings settings,
        LumaFrameWriter writer,
        UdpClient? udpClient,
        Func<bool> isUdpVerified,
        Action<string> log,
        CancellationToken ct)
    {
        var preset = settings.CurrentPreset;
        bool isHevc = string.Equals(settings.Codec, "hevc", StringComparison.OrdinalIgnoreCase);
        int outW = MakeEven((int)Math.Round(monitor.Width * (preset.ScalePercent / 100.0)));
        int outH = MakeEven((int)Math.Round(monitor.Height * (preset.ScalePercent / 100.0)));
        if (outW < 320) outW = monitor.Width;
        if (outH < 240) outH = monitor.Height;

        var encoders = GetCandidateEncoders(isHevc);

        foreach (var enc in encoders)
        {
            if (ct.IsCancellationRequested) return false;
            var args = BuildArgs(monitor, settings, enc, outW, outH, isHevc, preset.Bitrate);
            ActiveEncoderLabel = enc;
            log($"FFmpeg: {enc} • {outW}×{outH}@{settings.Fps} • {preset.Bitrate}");

            writer.WriteStreamConfig(isHevc ? "hevc" : "h264", outW, outH, settings.Fps);

            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = new Process { StartInfo = psi };
            try
            {
                proc.Start();
            }
            catch (Exception ex)
            {
                log($"Falha ao iniciar FFmpeg ({enc}): {ex.Message}");
                continue;
            }

            lock (_procLock) _activeProcess = proc;

            // Drena stderr assincronamente para nunca travar o pipe
            var errTail = new Queue<string>();
            var stderrTask = Task.Run(async () =>
            {
                try
                {
                    while (!proc.HasExited)
                    {
                        var line = await proc.StandardError.ReadLineAsync();
                        if (line == null) break;
                        lock (errTail)
                        {
                            errTail.Enqueue(line);
                            if (errTail.Count > 8) errTail.Dequeue();
                        }
                    }
                }
                catch { }
            });

            var splitter = new AnnexBSplitter(isHevc ? VideoCodec.Hevc : VideoCodec.Avc);
            var units = new List<AccessUnit>(4);
            var startTicks = Stopwatch.GetTimestamp();
            uint udpFrameId = 0;
            long framesSent = 0;

            try
            {
                var stdout = proc.StandardOutput.BaseStream;
                var buf = new byte[64 * 1024];
                while (!ct.IsCancellationRequested)
                {
                    int n = await stdout.ReadAsync(buf, ct);
                    if (n <= 0) break;

                    units.Clear();
                    splitter.Push(buf.AsSpan(0, n), units);
                    foreach (var au in units)
                    {
                        long ptsUs = (long)((Stopwatch.GetTimestamp() - startTicks) * 1_000_000.0 / Stopwatch.Frequency);
                        byte flags = (byte)((au.IsKeyframe ? LumaFrameProtocol.FlagKeyframe : 0) | (isHevc ? LumaFrameProtocol.FlagHevc : 0));

                        if (au.Config.Length > 0)
                        {
                            writer.WriteFrame(LumaFrameProtocol.TypeVideoConfig, flags, au.Config, ptsUs);
                        }
                        if (au.Data.Length == 0) continue;

                        if (udpClient != null && !au.IsKeyframe && isUdpVerified())
                        {
                            var pkts = LumaUdpFec.PacketizeFrame(++udpFrameId, au.Data, flags, (uint)(ptsUs / 1000L), enableFec: true);
                            foreach (var pkt in pkts)
                            {
                                udpClient.Send(pkt, pkt.Length);
                            }
                            framesSent++;
                        }
                        else
                        {
                            writer.WriteFrame(LumaFrameProtocol.TypeVideoFrame, flags, au.Data, ptsUs);
                            framesSent++;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                KillActive();
                return false;
            }
            catch
            {
                KillActive();
            }
            finally
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                try { await Task.WhenAny(stderrTask, Task.Delay(300)); } catch { }
                lock (_procLock) { if (ReferenceEquals(_activeProcess, proc)) _activeProcess = null; }
            }

            if (framesSent > 0) return true;
            log($"Encoder {enc} não produziu quadros; tentando próximo...");
        }

        return false;
    }

    private static string[] GetCandidateEncoders(bool isHevc)
    {
        if (OperatingSystem.IsMacOS())
        {
            return isHevc
                ? ["hevc_videotoolbox", "libx265", "libx264"]
                : ["h264_videotoolbox", "libx264"];
        }
        return isHevc
            ? ["hevc_nvenc", "hevc_qsv", "libx265", "libx264"]
            : ["h264_nvenc", "h264_qsv", "libx264"];
    }

    private static string BuildArgs(
        DesktopMonitor mon,
        DesktopSettings s,
        string encoder,
        int outW,
        int outH,
        bool isHevc,
        string bitrate)
    {
        int gop = Math.Max(30, s.Fps * 2);
        string inputPart;
        if (OperatingSystem.IsMacOS())
        {
            inputPart = $"-f avfoundation -framerate {s.Fps} -capture_cursor 1 -i \"{mon.AvFoundationIndex}:none\"";
        }
        else
        {
            var disp = Environment.GetEnvironmentVariable("DISPLAY") ?? ":0.0";
            inputPart = $"-f x11grab -framerate {s.Fps} -draw_mouse 1 -video_size {mon.Width}x{mon.Height} -i {disp}+{mon.X},{mon.Y}";
        }

        string vf = $"-vf scale={outW}:{outH},format=yuv420p";
        string encPart = encoder switch
        {
            "h264_videotoolbox" => $"-c:v h264_videotoolbox -realtime true -b:v {bitrate} -maxrate {bitrate} -g {gop} -bf 0",
            "hevc_videotoolbox" => $"-c:v hevc_videotoolbox -realtime true -b:v {bitrate} -maxrate {bitrate} -g {gop} -bf 0",
            "h264_nvenc" => $"-c:v h264_nvenc -preset p1 -tune ull -rc cbr -b:v {bitrate} -g {gop} -bf 0",
            "hevc_nvenc" => $"-c:v hevc_nvenc -preset p1 -tune ull -rc cbr -b:v {bitrate} -g {gop} -bf 0",
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -b:v {bitrate} -g {gop} -bf 0",
            "hevc_qsv" => $"-c:v hevc_qsv -preset veryfast -b:v {bitrate} -g {gop} -bf 0",
            "libx265" => $"-c:v libx265 -preset ultrafast -tune zerolatency -b:v {bitrate} -g {gop} -bf 0",
            _ => $"-c:v libx264 -preset ultrafast -tune zerolatency -b:v {bitrate} -maxrate {bitrate} -bufsize 2M -g {gop} -bf 0"
        };

        string outFmt = (isHevc && !encoder.Contains("264")) ? "hevc" : "h264";
        return $"-hide_banner -loglevel error -fflags nobuffer -flags low_delay {inputPart} {vf} {encPart} -f {outFmt} pipe:1";
    }

    private static int MakeEven(int v) => Math.Max(2, v & ~1);
}

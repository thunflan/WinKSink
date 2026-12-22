using System.Diagnostics;
using System.Runtime.InteropServices;
using LumaDesk.Display;
using LumaDesk.Protocol;
using Microsoft.Win32.SafeHandles;

namespace LumaDesk.Streaming;

public sealed record FfmpegStreamSpec(
    MonitorTarget Monitor,
    int Fps,
    string Bitrate,
    int LatencyMode,
    int ScalePercent,
    string Codec, // "h264" or "hevc"
    int CaptureMode, // 0=Auto, 1=DXGI, 2=GDI
    int EncoderChoice // 0=Auto, 1=NVENC, 2=QSV, 3=AMF, 4=CPU
);

public enum FfmpegRunOutcome
{
    RestartRequested,
    Stopped,
    Failed
}

/// <summary>
/// Executa ffmpeg.exe com blindagem total:
/// - Drena StandardError assincronamente em ring buffer (evita congelamento do pipe de 4KB do Windows).
/// - Drena StandardOutput atomicamente via PeekNamedPipe (0 ms de atraso e sem cortar keyframes IDR).
/// - Verifica se gfxcapture suporta hmonitor (FFmpeg 9+) e se ddagrab suporta dup_frames.
/// - Fallback automático de captura (gfxcapture → ddagrab → gdigrab) e encoder (GPU → CPU).
/// </summary>
public sealed class FfmpegRunner
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PeekNamedPipe(
        SafeFileHandle hNamedPipe,
        IntPtr lpBuffer,
        uint nBufferSize,
        IntPtr lpBytesRead,
        out uint lpTotalBytesAvail,
        IntPtr lpBytesLeftThisMessage);

    private readonly object _procLock = new();
    private Process? _activeProcess;
    private bool _probedFilters;
    private bool _hasGfxCaptureHmonitor;
    private bool _ddagrabHasDupFrames;
    private readonly Dictionary<string, string> _bestHwEncoderCache = new();
    private readonly Queue<string> _stderrRing = new();

    public string ActiveEncoderLabel { get; private set; } = "—";
    public string ActiveCaptureLabel { get; private set; } = "—";

    public static string? FindFfmpeg()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(local)) return local;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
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

    public async Task<FfmpegRunOutcome> RunOnceAsync(
        string ffmpegPath,
        FfmpegStreamSpec spec,
        LumaFrameWriter writer,
        Func<bool> isRestartRequested,
        Action<string> log,
        CancellationToken token)
    {
        bool isHevc = string.Equals(spec.Codec, "hevc", StringComparison.OrdinalIgnoreCase);
        var videoCodec = isHevc ? VideoCodec.Hevc : VideoCodec.Avc;
        var codecFlag = isHevc ? LumaFrameProtocol.FlagHevc : (byte)0;

        EnsureProbedFilters(ffmpegPath);
        var captureTiers = BuildCaptureTiers(spec.CaptureMode, _hasGfxCaptureHmonitor);
        var encoderCandidates = BuildEncoderCandidates(ffmpegPath, spec.EncoderChoice, isHevc);

        int outW = Math.Max(16, (int)(spec.Monitor.Width * (spec.ScalePercent / 100.0)) & ~1);
        int outH = Math.Max(16, (int)(spec.Monitor.Height * (spec.ScalePercent / 100.0)) & ~1);

        foreach (var encoder in encoderCandidates)
        {
            foreach (var capture in captureTiers)
            {
                if (token.IsCancellationRequested) return FfmpegRunOutcome.Stopped;
                if (isRestartRequested()) return FfmpegRunOutcome.RestartRequested;

                ActiveEncoderLabel = ShortEncoderName(encoder);
                ActiveCaptureLabel = capture;

                writer.WriteStreamConfig(isHevc ? "hevc" : "h264", outW, outH, spec.Fps);
                var args = BuildArgs(spec, outW, outH, encoder, capture, isHevc, _ddagrabHasDupFrames);
                log($"FFmpeg: {capture} + {encoder} • {outW}×{outH}@{spec.Fps} • {spec.Bitrate}");

                lock (_stderrRing) _stderrRing.Clear();
                var startedAt = Stopwatch.GetTimestamp();
                bool producedVideo = false;

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                Process? proc = null;
                try
                {
                    proc = Process.Start(psi);
                    if (proc == null)
                    {
                        log("Falha ao iniciar processo ffmpeg.exe.");
                        continue;
                    }

                    lock (_procLock) _activeProcess = proc;

                    // CRÍTICO: drena StandardError continuamente para nunca congelar o pipe do Windows
                    var stderrTask = Task.Run(async () =>
                    {
                        try
                        {
                            while (!proc.HasExited)
                            {
                                var line = await proc.StandardError.ReadLineAsync();
                                if (line == null) break;
                                lock (_stderrRing)
                                {
                                    _stderrRing.Enqueue(line);
                                    while (_stderrRing.Count > 100) _stderrRing.Dequeue();
                                }
                            }
                        }
                        catch { }
                    });

                    var stream = proc.StandardOutput.BaseStream;
                    var readBuf = new byte[64 * 1024];
                    var splitter = new AnnexBSplitter(videoCodec);
                    var aus = new List<AccessUnit>(8);
                    byte[]? lastConfig = null;
                    long frameStartTicks = Stopwatch.GetTimestamp();

                    while (!token.IsCancellationRequested && !isRestartRequested())
                    {
                        int n = await stream.ReadAsync(readBuf, token);
                        if (n <= 0) break;

                        aus.Clear();
                        splitter.Push(readBuf.AsSpan(0, n), aus);

                        // Drena todos os bytes já disponíveis no pipe para não dividir keyframes IDR grandes
                        if (stream is FileStream fs && !fs.SafeFileHandle.IsInvalid && !fs.SafeFileHandle.IsClosed)
                        {
                            while (!token.IsCancellationRequested && !isRestartRequested() &&
                                   PeekNamedPipe(fs.SafeFileHandle, IntPtr.Zero, 0, IntPtr.Zero, out uint avail, IntPtr.Zero) &&
                                   avail > 0)
                            {
                                int toRead = Math.Min(readBuf.Length, (int)avail);
                                int extra = await stream.ReadAsync(readBuf.AsMemory(0, toRead), token);
                                if (extra <= 0) break;
                                splitter.Push(readBuf.AsSpan(0, extra), aus);
                            }
                        }

                        // Sem mais bytes imediatos no pipe -> FFmpeg concluiu o pacote atual
                        splitter.FlushPending(aus);
                        EmitAccessUnits(aus, writer, codecFlag, frameStartTicks, ref lastConfig, ref producedVideo);
                    }

                    // Flush final
                    if (!token.IsCancellationRequested && !isRestartRequested())
                    {
                        aus.Clear();
                        splitter.FlushPending(aus);
                        EmitAccessUnits(aus, writer, codecFlag, frameStartTicks, ref lastConfig, ref producedVideo);
                    }

                    KillActive();
                    try { await Task.WhenAny(stderrTask, Task.Delay(300)); } catch { }
                }
                catch (OperationCanceledException)
                {
                    return FfmpegRunOutcome.Stopped;
                }
                catch (IOException)
                {
                    return FfmpegRunOutcome.Failed;
                }
                catch (Exception ex)
                {
                    log($"Erro no FFmpeg ({capture}/{encoder}): {ex.Message}");
                }
                finally
                {
                    lock (_procLock)
                    {
                        if (_activeProcess == proc) _activeProcess = null;
                    }
                    if (proc != null)
                    {
                        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                        proc.Dispose();
                    }
                }

                if (token.IsCancellationRequested) return FfmpegRunOutcome.Stopped;
                if (isRestartRequested()) return FfmpegRunOutcome.RestartRequested;

                double elapsedSec = (Stopwatch.GetTimestamp() - startedAt) / (double)Stopwatch.Frequency;
                if (!producedVideo && elapsedSec < 3.0)
                {
                    string tail;
                    lock (_stderrRing) tail = string.Join(" | ", _stderrRing.TakeLast(3));
                    log($"Tentativa falhou ({capture}/{encoder}), tentando fallback... {tail}");
                    continue;
                }

                return FfmpegRunOutcome.Failed;
            }
        }

        return FfmpegRunOutcome.Failed;
    }

    private static void EmitAccessUnits(
        List<AccessUnit> aus,
        LumaFrameWriter writer,
        byte codecFlag,
        long startTicks,
        ref byte[]? lastConfig,
        ref bool producedVideo)
    {
        if (aus.Count == 0) return;
        foreach (var au in aus)
        {
            long ptsUs = (Stopwatch.GetTimestamp() - startTicks) * 1_000_000L / Stopwatch.Frequency;
            if (au.Config.Length > 0)
            {
                bool changed = lastConfig == null || !au.Config.AsSpan().SequenceEqual(lastConfig);
                if (changed || au.IsKeyframe)
                {
                    lastConfig = au.Config;
                    writer.WriteFrame(LumaFrameProtocol.TypeVideoConfig, codecFlag, au.Config, ptsUs);
                }
            }
            else if (au.IsKeyframe && lastConfig != null)
            {
                // Garante SPS/PPS/VPS antes de todo keyframe mesmo sem dump_extra
                writer.WriteFrame(LumaFrameProtocol.TypeVideoConfig, codecFlag, lastConfig, ptsUs);
            }

            if (au.Data.Length > 0)
            {
                byte flags = codecFlag;
                if (au.IsKeyframe) flags |= LumaFrameProtocol.FlagKeyframe;
                writer.WriteFrame(LumaFrameProtocol.TypeVideoFrame, flags, au.Data, ptsUs);
                producedVideo = true;
            }
        }
    }

    private static List<string> BuildCaptureTiers(int captureMode, bool hasGfxCaptureHmonitor)
    {
        if (captureMode == 2) return ["gdigrab"];
        if (captureMode == 1)
        {
            return hasGfxCaptureHmonitor ? ["gfxcapture", "ddagrab", "gdigrab"] : ["ddagrab", "gdigrab"];
        }
        return hasGfxCaptureHmonitor ? ["gfxcapture", "ddagrab", "gdigrab"] : ["ddagrab", "gdigrab"];
    }

    private List<string> BuildEncoderCandidates(string ffmpegPath, int choice, bool isHevc)
    {
        var sw = isHevc ? "libx265" : "libx264";
        return choice switch
        {
            1 => [isHevc ? "hevc_nvenc" : "h264_nvenc", sw],
            2 => [isHevc ? "hevc_qsv" : "h264_qsv", sw],
            3 => [isHevc ? "hevc_amf" : "h264_amf", sw],
            4 => [sw],
            _ => BuildAutoEncoders(ffmpegPath, isHevc, sw)
        };
    }

    private List<string> BuildAutoEncoders(string ffmpegPath, bool isHevc, string sw)
    {
        var key = isHevc ? "hevc" : "h264";
        if (!_bestHwEncoderCache.TryGetValue(key, out var cached))
        {
            cached = ProbeBestHardwareEncoder(ffmpegPath, isHevc);
            _bestHwEncoderCache[key] = cached;
        }
        return cached == sw ? [sw] : [cached, sw];
    }

    private static string ProbeBestHardwareEncoder(string ffmpegPath, bool isHevc)
    {
        var prefix = isHevc ? "hevc" : "h264";
        foreach (var candidate in new[] { $"{prefix}_nvenc", $"{prefix}_qsv", $"{prefix}_amf" })
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = $"-hide_banner -loglevel error -f lavfi -i color=black:s=256x256:d=0.1 -c:v {candidate} -f null -",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) continue;
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                if (p.WaitForExit(1200) && p.ExitCode == 0)
                {
                    Task.WaitAll([outTask, errTask], 200);
                    return candidate;
                }
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            }
            catch { }
        }
        return isHevc ? "libx265" : "libx264";
    }

    private void EnsureProbedFilters(string ffmpegPath)
    {
        if (_probedFilters) return;
        _probedFilters = true;

        var gfxHelp = ReadFilterHelp(ffmpegPath, "gfxcapture");
        _hasGfxCaptureHmonitor = gfxHelp.Contains("gfxcapture", StringComparison.OrdinalIgnoreCase) &&
                                 gfxHelp.Contains("hmonitor", StringComparison.OrdinalIgnoreCase) &&
                                 !gfxHelp.Contains("Unknown filter", StringComparison.OrdinalIgnoreCase);

        var ddaHelp = ReadFilterHelp(ffmpegPath, "ddagrab");
        _ddagrabHasDupFrames = ddaHelp.Contains("dup_frames", StringComparison.OrdinalIgnoreCase) &&
                               !ddaHelp.Contains("Unknown filter", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadFilterHelp(string ffmpegPath, string filterName)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-hide_banner -h filter={filterName}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return "";
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(2000))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return "";
            }
            Task.WaitAll([outTask, errTask], 300);
            return outTask.Result + errTask.Result;
        }
        catch
        {
            return "";
        }
    }

    private static string BuildArgs(
        FfmpegStreamSpec spec,
        int outW,
        int outH,
        string encoder,
        string capture,
        bool isHevc,
        bool ddagrabHasDupFrames)
    {
        var mon = spec.Monitor;
        int srcW = Math.Max(16, mon.Width & ~1);
        int srcH = Math.Max(16, mon.Height & ~1);
        int gop = spec.LatencyMode switch { 0 => 30, 1 => 60, _ => 90 };
        var fmt = isHevc ? "hevc" : "h264";
        var b = spec.Bitrate;

        var encoderArgs = encoder switch
        {
            "h264_nvenc" or "hevc_nvenc" =>
                $"-c:v {encoder} -preset p1 -tune ull -zerolatency 1 -delay 0 -forced-idr 1 -rc cbr -b:v {b} -maxrate {b} -bufsize {b} -bf 0 -g {gop}",
            "h264_qsv" or "hevc_qsv" =>
                $"-c:v {encoder} -preset veryfast -low_power 1 -async_depth 1 -low_delay_brc 1 -b:v {b} -maxrate {b} -bufsize {b} -bf 0 -g {gop}",
            "h264_amf" or "hevc_amf" =>
                $"-c:v {encoder} -usage ultralowlatency -quality speed -rc cbr -b:v {b} -maxrate {b} -bufsize {b} -bf 0 -g {gop}",
            "libx265" =>
                $"-c:v libx265 -preset ultrafast -tune zerolatency -x265-params \"repeat-headers=1:bframes=0:scenecut=0:rc-lookahead=0:keyint={gop}:min-keyint={gop}\" -b:v {b} -maxrate {b} -bufsize {b}",
            _ =>
                $"-c:v libx264 -preset ultrafast -tune zerolatency -x264-params \"sliced-threads=1:rc-lookahead=0:sync-lookahead=0:ref=1:bframes=0:scenecut=0:repeat-headers=1\" -b:v {b} -maxrate {b} -bufsize {b} -bf 0 -g {gop}"
        };

        var scaleFilter = spec.ScalePercent < 100 ? $"scale={outW}:{outH}," : "";
        var commonPrefix = "-hide_banner -loglevel warning -fflags nobuffer+flush_packets -flags low_delay -avioflags direct -probesize 32 -analyzeduration 0";
        var commonOut = $"-flush_packets 1 -max_delay 0 -f {fmt} pipe:1";
        var dupOpt = ddagrabHasDupFrames ? ":dup_frames=1" : "";

        return capture switch
        {
            "gfxcapture" =>
                $"{commonPrefix} -f lavfi -i gfxcapture=hmonitor={(long)mon.HMonitor}:max_framerate={spec.Fps}:capture_cursor=1:width={outW}:height={outH}:resize_mode=scale_aspect " +
                $"-vf hwdownload,format=bgra,format=yuv420p {encoderArgs} {commonOut}",

            "ddagrab" =>
                $"{commonPrefix} -f lavfi -i ddagrab=output_idx={Math.Max(0, mon.DxgiOutputIndex)}:framerate={spec.Fps}:draw_mouse=1{dupOpt} " +
                $"-vf hwdownload,format=bgra,{scaleFilter}format=yuv420p {encoderArgs} {commonOut}",

            _ =>
                $"{commonPrefix} -f gdigrab -framerate {spec.Fps} -offset_x {mon.X} -offset_y {mon.Y} -video_size {srcW}x{srcH} -draw_mouse 1 -i desktop " +
                $"-vf {scaleFilter}format=yuv420p {encoderArgs} {commonOut}"
        };
    }

    private static string ShortEncoderName(string enc) => enc switch
    {
        "h264_nvenc" or "hevc_nvenc" => "NVENC",
        "h264_qsv" or "hevc_qsv" => "QSV",
        "h264_amf" or "hevc_amf" => "AMF",
        "libx265" => "x265",
        _ => "x264"
    };
}

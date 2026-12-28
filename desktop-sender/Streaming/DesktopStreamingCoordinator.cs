using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LumaDesk.Desktop.Config;
using LumaDesk.Desktop.Display;
using LumaDesk.Desktop.Input;
using LumaDesk.Protocol;
using LumaDesk.Security;

namespace LumaDesk.Desktop.Streaming;

public sealed record DesktopSessionSnapshot(bool IsActive, bool IsConnected, string StatusText, string TelemetryText);

/// <summary>
/// Coordenador de sessão Linux/macOS compatível 100% com o protocolo LumaFrame v1,
/// pareamento seguro HMAC-SHA256 por PIN, UDP+FEC com fallback TCP e entrada nativa.
/// </summary>
public sealed class DesktopStreamingCoordinator : IDisposable
{
    private readonly DesktopSettings _settings;
    private readonly CrossPlatformInput _input = new();
    private readonly DesktopFfmpegRunner _ffmpeg = new();

    private CancellationTokenSource? _sessionCts;
    private DesktopMonitor? _activeMonitor;
    private StreamWriter? _controlWriter;
    private readonly object _ctrlWriteLock = new();
    private volatile bool _udpVerified;
    private string _activeHost = "";
    private string _activeTransport = "";

    public bool IsActive => _sessionCts != null;
    public bool IsConnected { get; private set; }

    public event Action<DesktopSessionSnapshot>? StateChanged;
    public event Action<string>? LogLine;
    public event Action? RemoteSettingsChanged;
    public Func<string, string?, Task<(bool Confirmed, string Pin, bool Remember)>>? PinProviderAsync { get; set; }

    private sealed class AuthAbortedException(string msg) : Exception(msg);

    public DesktopStreamingCoordinator(DesktopSettings settings)
    {
        _settings = settings;
    }

    public void StartSession(DesktopMonitor monitor, string host, int mediaPort, string transportLabel)
    {
        StopSession();
        _activeMonitor = monitor;
        _activeHost = host;
        _activeTransport = transportLabel;
        var cts = new CancellationTokenSource();
        _sessionCts = cts;
        int controlPort = mediaPort == LumaFrameProtocol.DefaultMediaPort
            ? LumaFrameProtocol.DefaultControlPort
            : mediaPort + 10;

        EmitState(true, false, $"Conectando em {host}:{mediaPort}...", "");
        _ = Task.Run(() => RunWithReconnectAsync(cts, host, mediaPort, controlPort, cts.Token), cts.Token);
    }

    public void ApplyLiveSettings()
    {
        _settings.Save();
        if (IsConnected)
        {
            SendSyncToAndroid();
            _ffmpeg.KillActive();
        }
    }

    public void StopSession()
    {
        var cts = _sessionCts;
        _sessionCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        _ffmpeg.KillActive();
        _input.ReleaseAll();
        IsConnected = false;
        lock (_ctrlWriteLock) _controlWriter = null;
        EmitState(false, false, "Desconectado", "");
    }

    private async Task RunWithReconnectAsync(CancellationTokenSource myCts, string host, int mediaPort, int controlPort, CancellationToken ct)
    {
        try
        {
            var ffmpegPath = DesktopFfmpegRunner.FindFfmpeg();
            if (ffmpegPath == null)
            {
                Log("ERRO: ffmpeg não encontrado. Instale com 'brew install ffmpeg' (macOS) ou 'sudo apt install ffmpeg' (Linux).");
                EmitState(false, false, "ffmpeg não encontrado", "");
                return;
            }

            int attempt = 0;
            while (!ct.IsCancellationRequested)
            {
                attempt++;
                try
                {
                    await RunSingleConnectionAsync(ffmpegPath, host, mediaPort, controlPort, ct);
                    attempt = 0;
                }
                catch (AuthAbortedException aex)
                {
                    Log($"Autenticação encerrada: {aex.Message}");
                    EmitState(false, false, aex.Message, "");
                    break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    Log($"Conexão interrompida ({ex.Message}); tentando novamente ({attempt})...");
                    EmitState(true, false, $"Reconectando em {host} ({attempt})...", "");
                }
                finally
                {
                    _input.ReleaseAll();
                    IsConnected = false;
                    lock (_ctrlWriteLock) _controlWriter = null;
                }

                if (ct.IsCancellationRequested) break;
                try { await Task.Delay(attempt == 1 ? 600 : 1500, ct); } catch { break; }
            }
        }
        finally
        {
            if (ReferenceEquals(_sessionCts, myCts))
            {
                _sessionCts = null;
                IsConnected = false;
                EmitState(false, false, "Desconectado", "");
            }
        }
    }

    private async Task RunSingleConnectionAsync(string ffmpegPath, string host, int mediaPort, int controlPort, CancellationToken ct)
    {
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var connToken = connCts.Token;

        // 1. Conecta no controle (:47999) e autentica via CHALLENGE -> AUTH / PAIR
        using var ctrlTcp = new TcpClient { NoDelay = true };
        using (var c = CancellationTokenSource.CreateLinkedTokenSource(connToken))
        {
            c.CancelAfter(4000);
            await ctrlTcp.ConnectAsync(host, controlPort, c.Token);
        }

        var utf8NoBom = new UTF8Encoding(false);
        using var ctrlReader = new StreamReader(ctrlTcp.GetStream(), utf8NoBom);
        var ctrlWriter = new StreamWriter(ctrlTcp.GetStream(), utf8NoBom) { AutoFlush = true, NewLine = "\n" };
        var sessionToken = await AuthenticateAsync(ctrlReader, ctrlWriter, host, connToken);

        // 2. Conecta na mídia (:47989) e envia TYPE_AUTH com o sessionToken
        using var mediaTcp = new TcpClient { NoDelay = true };
        using (var c = CancellationTokenSource.CreateLinkedTokenSource(connToken))
        {
            c.CancelAfter(4000);
            await mediaTcp.ConnectAsync(host, mediaPort, c.Token);
        }

        var writer = new LumaFrameWriter(mediaTcp.GetStream());
        writer.WriteAuthToken(sessionToken);
        IsConnected = true;
        Log($"Conectado e autenticado em {host}:{mediaPort} ({_activeTransport})");

        var ctrlTask = Task.Run(() => RunControlLoopAsync(ctrlReader, ctrlWriter, connCts), connToken);
        var hbTask = Task.Run(async () =>
        {
            var startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            while (!connToken.IsCancellationRequested)
            {
                try { await Task.Delay(1000, connToken); } catch { break; }
                try
                {
                    long ptsUs = (long)((System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1_000_000.0 / System.Diagnostics.Stopwatch.Frequency);
                    writer.WriteHeartbeat(ptsUs);
                }
                catch { connCts.Cancel(); break; }
            }
        }, connToken);

        try
        {
            while (!connToken.IsCancellationRequested)
            {
                var mon = _activeMonitor!;
                _udpVerified = false;
                using var udp = _settings.TransportMode != 2 ? CreateUdpClient(mediaTcp, host) : null;
                if (udp != null)
                {
                    var probe = Encoding.UTF8.GetBytes("LUMADESK_UDP_PROBE");
                    _ = Task.Run(async () =>
                    {
                        for (int i = 0; i < 4 && !_udpVerified && !connToken.IsCancellationRequested; i++)
                        {
                            try { await udp.SendAsync(probe, probe.Length); } catch { }
                            try { await Task.Delay(300, connToken); } catch { break; }
                        }
                    }, connToken);
                }

                EmitConnectedTelemetry();
                var ok = await _ffmpeg.RunAsync(ffmpegPath, mon, _settings, writer, udp, () => _udpVerified, Log, connToken);
                if (!ok) break;
            }
        }
        finally
        {
            try { connCts.Cancel(); } catch { }
            try { await Task.WhenAny(ctrlTask, Task.Delay(250)); } catch { }
            try { await Task.WhenAny(hbTask, Task.Delay(200)); } catch { }
        }
    }

    private async Task<string> AuthenticateAsync(StreamReader reader, StreamWriter writer, string host, CancellationToken ct)
    {
        await writer.WriteLineAsync("HELLO");
        var challengeLine = await reader.ReadLineAsync(ct)
            ?? throw new IOException("Tablet encerrou a conexão antes do desafio.");
        var cParts = challengeLine.TrimStart('\uFEFF').Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (cParts.Length < 3 || cParts[0] != "CHALLENGE")
            throw new IOException($"Resposta inesperada: {challengeLine}");

        var tabletId = cParts[1].Trim();
        var serverNonce = cParts[2].Trim();
        var pcName = LumaAuth.SanitizeField(Environment.MachineName, 40);
        var clientId = _settings.ClientId;

        if (_settings.TrustedTablets.TryGetValue(tabletId, out var savedSecret) && !string.IsNullOrWhiteSpace(savedSecret))
        {
            var proof = LumaAuth.ComputeAuthProof(savedSecret, clientId, tabletId, serverNonce);
            await writer.WriteLineAsync($"AUTH|{clientId}|{pcName}|{proof}");
            var resp = (await reader.ReadLineAsync(ct))?.TrimStart('\uFEFF').Trim() ?? "";
            if (resp.StartsWith("AUTH_OK ", StringComparison.Ordinal))
            {
                Log("Pareamento salvo reconhecido (PIN dispensado).");
                return resp["AUTH_OK ".Length..].Trim();
            }
            _settings.TrustedTablets.Remove(tabletId);
            _settings.Save();
        }

        if (PinProviderAsync == null)
            throw new AuthAbortedException("Pareamento por PIN necessário.");

        string? lastErr = null;
        while (!ct.IsCancellationRequested)
        {
            EmitState(true, false, $"Aguardando PIN do tablet ({host})...", "");
            var prompt = await PinProviderAsync(host, lastErr);
            if (!prompt.Confirmed)
                throw new AuthAbortedException("Pareamento cancelado pelo usuário.");

            var pinKey = LumaAuth.DerivePinKey(prompt.Pin, tabletId, serverNonce);
            var clientNonce = LumaAuth.GenerateRandomHex(16);
            var pairProof = LumaAuth.ComputePairProof(pinKey, clientId, clientNonce);
            await writer.WriteLineAsync($"PAIR|{clientId}|{pcName}|{clientNonce}|{pairProof}|{(prompt.Remember ? 1 : 0)}");

            var resp = (await reader.ReadLineAsync(ct))?.TrimStart('\uFEFF').Trim() ?? "";
            if (resp.StartsWith("AUTH_OK ", StringComparison.Ordinal))
            {
                if (prompt.Remember)
                {
                    var secret = LumaAuth.DeriveSharedSecretHex(pinKey, clientId, tabletId, serverNonce, clientNonce);
                    _settings.TrustedTablets[tabletId] = secret;
                    _settings.Save();
                    Log("Pareamento salvo — próximas conexões não pedirão PIN.");
                }
                return resp["AUTH_OK ".Length..].Trim();
            }

            if (resp.StartsWith("AUTH_ERR BAD_PIN", StringComparison.Ordinal))
            {
                lastErr = "PIN incorreto. Tente novamente.";
                continue;
            }
            throw new AuthAbortedException($"Falha na autenticação ({resp}).");
        }
        throw new OperationCanceledException(ct);
    }

    private async Task RunControlLoopAsync(StreamReader reader, StreamWriter writer, CancellationTokenSource connCts)
    {
        var ct = connCts.Token;
        lock (_ctrlWriteLock) _controlWriter = writer;
        SendSyncToAndroid();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                HandleControlLine(line.TrimStart('\uFEFF'));
            }
        }
        catch { }
        finally
        {
            lock (_ctrlWriteLock) _controlWriter = null;
            _input.ReleaseAll();
        }
    }

    private void HandleControlLine(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;
        var mon = _activeMonitor;

        switch (parts[0])
        {
            case "MM" when _settings.InputEnabled && mon != null && parts.Length >= 3:
                if (TryFloat(parts[1], out var nx) && TryFloat(parts[2], out var ny))
                    _input.MoveMouseAbsolute(mon.X, mon.Y, mon.Width, mon.Height, nx, ny);
                break;
            case "MR" when _settings.InputEnabled && parts.Length >= 3:
                if (TryFloat(parts[1], out var dx) && TryFloat(parts[2], out var dy))
                    _input.MoveMouseRelative(dx, dy);
                break;
            case "MD" when _settings.InputEnabled && parts.Length >= 2:
                if (int.TryParse(parts[1], out var bD)) _input.MouseButton(bD, true);
                break;
            case "MU" when _settings.InputEnabled && parts.Length >= 2:
                if (int.TryParse(parts[1], out var bU)) _input.MouseButton(bU, false);
                break;
            case "MW" when _settings.InputEnabled && parts.Length >= 2:
                if (TryFloat(parts[1], out var v)) _input.MouseWheel(v);
                break;
            case "TCH" when _settings.InputEnabled && mon != null && parts.Length >= 5:
                if (parts[1].Length > 0 && int.TryParse(parts[2], out var slot) &&
                    TryFloat(parts[3], out var tx) && TryFloat(parts[4], out var ty))
                    _input.HandleTouchAsMouse(parts[1][0], slot, mon.X, mon.Y, mon.Width, mon.Height, tx, ty);
                break;
            case "CFG" when parts.Length >= 5:
                if (int.TryParse(parts[1], out var fps) && int.TryParse(parts[3], out var lat) && int.TryParse(parts[4], out var scale))
                {
                    _settings.Fps = fps;
                    _settings.LatencyMode = Math.Clamp(lat, 0, 2);
                    var idx = Array.FindIndex(DesktopSettings.QualityPresets,
                        p => string.Equals(p.Bitrate, parts[2], StringComparison.OrdinalIgnoreCase) && p.ScalePercent == scale);
                    if (idx >= 0) _settings.QualityIndex = idx;
                    if (parts.Length >= 6)
                        _settings.Codec = string.Equals(parts[5], "hevc", StringComparison.OrdinalIgnoreCase) ? "hevc" : "h264";
                    _settings.Save();
                    RemoteSettingsChanged?.Invoke();
                    SendSyncToAndroid();
                    _ffmpeg.KillActive();
                }
                break;
            case "UDPOK":
                if (!_udpVerified)
                {
                    _udpVerified = true;
                    EmitConnectedTelemetry();
                }
                break;
            case "PING" when parts.Length >= 2:
                SendControlLine($"PONG {parts[1]}");
                break;
        }
    }

    private void SendSyncToAndroid()
    {
        var p = _settings.CurrentPreset;
        SendControlLine($"SYNC {_settings.Fps} {p.Bitrate} {_settings.LatencyMode} {p.ScalePercent} {_settings.Codec} 0 0");
    }

    private void SendControlLine(string line)
    {
        lock (_ctrlWriteLock)
        {
            try { _controlWriter?.WriteLine(line); } catch { }
        }
    }

    private static UdpClient? CreateUdpClient(TcpClient mediaTcp, string host)
    {
        try
        {
            var localIp = (mediaTcp.Client.LocalEndPoint as IPEndPoint)?.Address;
            if (localIp != null && localIp.IsIPv4MappedToIPv6) localIp = localIp.MapToIPv4();
            var udp = localIp != null && localIp.AddressFamily == AddressFamily.InterNetwork
                ? new UdpClient(new IPEndPoint(localIp, 0))
                : new UdpClient();
            udp.Connect(host, LumaUdpFec.DefaultUdpPort);
            return udp;
        }
        catch { return null; }
    }

    private void EmitConnectedTelemetry()
    {
        var codec = _settings.Codec.Equals("hevc", StringComparison.OrdinalIgnoreCase) ? "HEVC" : "H.264";
        var proto = _udpVerified ? "UDP+FEC" : "TCP";
        EmitState(true, true, $"Transmitindo para {_activeHost}",
            $"{_settings.Fps} FPS • {codec} • {_ffmpeg.ActiveEncoderLabel} • {proto} ({_activeTransport})");
    }

    private void EmitState(bool active, bool connected, string status, string telemetry) =>
        StateChanged?.Invoke(new DesktopSessionSnapshot(active, connected, status, telemetry));

    private void Log(string msg) => LogLine?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");

    private static bool TryFloat(string s, out float value) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    public void Dispose()
    {
        StopSession();
        _input.Dispose();
    }
}

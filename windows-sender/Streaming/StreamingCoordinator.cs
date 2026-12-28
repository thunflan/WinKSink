using System.Globalization;
using System.Net.Sockets;
using System.Text;
using LumaDesk.Audio;
using LumaDesk.Config;
using LumaDesk.Display;
using LumaDesk.Input;
using LumaDesk.Protocol;

namespace LumaDesk.Streaming;

public sealed record SessionSnapshot(
    bool IsActive,
    bool IsConnected,
    string StatusText,
    string TelemetryText,
    bool AudioEnabled
);

/// <summary>
/// Coordena a sessão completa com reconexão automática contínua (backoff 500ms→1s→2s),
/// LumaFrameWriter thread-safe (:9000), canal de controle bidirecional (:9001),
/// heartbeat (1s), áudio WASAPI opcional e injeção de entrada Zero-ADM.
/// </summary>
public sealed class StreamingCoordinator : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Win32Input _input = new();
    private readonly DxgiMfRunner _dxgiMf = new();
    private readonly FfmpegRunner _ffmpeg = new();
    private readonly WasapiAudioStreamer _audio = new();
    private string _activeEngineTag = "—";

    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _activeAttemptCts;
    private volatile bool _restartRequested;
    private volatile bool _udpVerified;
    private MonitorTarget? _activeMonitor;
    private LumaFrameWriter? _activeWriter;
    private StreamWriter? _controlWriter;
    private readonly object _ctrlWriteLock = new();
    private string _activeHost = "";
    private string _activeTransport = "";

    public bool IsActive => _sessionCts != null;
    public bool IsConnected { get; private set; }

    public event Action<SessionSnapshot>? StateChanged;
    public event Action<string>? LogLine;
    public event Action? RemoteSettingsChanged;
    public Func<string, string?, (bool Confirmed, string Pin, bool Remember)>? PinProvider { get; set; }

    private sealed class AuthAbortedException(string message) : Exception(message);

    public StreamingCoordinator(AppSettings settings)
    {
        _settings = settings;
    }

    public void StartSession(MonitorTarget monitor, string host, int mediaPort, string transportLabel)
    {
        StopSession();
        _activeMonitor = monitor;
        _activeHost = host;
        _activeTransport = transportLabel;
        var cts = new CancellationTokenSource();
        _sessionCts = cts;
        var token = cts.Token;

        int controlPort = mediaPort == LumaFrameProtocol.DefaultMediaPort
            ? LumaFrameProtocol.DefaultControlPort
            : mediaPort + 10;
        EmitState(true, false, $"Conectando em {host}:{mediaPort} ({transportLabel})...", "");
        _ = Task.Run(() => RunWithReconnectAsync(cts, host, mediaPort, controlPort, token), token);
    }

    public void UpdateMonitor(MonitorTarget monitor)
    {
        _activeMonitor = monitor;
        RequestEncoderRestart();
    }

    public void ApplyLiveSettings()
    {
        _settings.Save();
        if (IsConnected)
        {
            Log("Aplicando novos ajustes de vídeo...");
            SendSyncToAndroid();
            UpdateAudioState();
            RequestEncoderRestart();
        }
        else if (IsActive)
        {
            Log("Tentando reconectar imediatamente com os novos ajustes...");
            try { _activeAttemptCts?.Cancel(); } catch { }
        }
    }

    public void ToggleAudio()
    {
        _settings.AudioEnabled = !_settings.AudioEnabled;
        _settings.Save();
        UpdateAudioState();
        SendSyncToAndroid();
        EmitCurrentConnectedState();
    }

    public void RequestEncoderRestart()
    {
        if (!IsConnected) return;
        _restartRequested = true;
        _ffmpeg.KillActive();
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
        _restartRequested = false;
        _ffmpeg.KillActive();
        _audio.Stop();
        _input.ReleaseAll();
        IsConnected = false;
        _activeWriter = null;
        lock (_ctrlWriteLock) _controlWriter = null;
        EmitState(false, false, "Desconectado", "");
    }

    private async Task RunWithReconnectAsync(CancellationTokenSource myCts, string host, int mediaPort, int controlPort, CancellationToken token)
    {
        try
        {
            var ffmpegPath = FfmpegRunner.FindFfmpeg();
            if (ffmpegPath == null && _settings.EngineMode == 1)
            {
                Log("ERRO: ffmpeg.exe não encontrado na pasta do LumaDesk.exe.");
                EmitState(false, false, "ffmpeg.exe ausente", "");
                return;
            }

            int attempt = 0;
            while (!token.IsCancellationRequested)
            {
                attempt++;
                try
                {
                    await RunSingleConnectionAsync(ffmpegPath, host, mediaPort, controlPort, token);
                    attempt = 0;
                }
                catch (AuthAbortedException aex)
                {
                    Log($"Autenticação encerrada: {aex.Message}");
                    EmitState(false, false, aex.Message, "");
                    break;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    Log($"Tempo esgotado ao conectar em {host}:{mediaPort} (tentativa {attempt}).");
                    EmitState(true, false, $"Sem resposta de {host}:{mediaPort} — tentando ({attempt})...", "");
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Log($"Não foi possível conectar em {host}:{mediaPort} ({ex.Message})");
                    EmitState(true, false, $"Sem resposta de {host}:{mediaPort} — tentando ({attempt})...", "");
                }
                finally
                {
                    _audio.Stop();
                    _input.ReleaseAll();
                    IsConnected = false;
                    _activeWriter = null;
                    lock (_ctrlWriteLock) _controlWriter = null;
                }

                if (token.IsCancellationRequested) break;

                int backoffMs = attempt switch { 1 => 500, 2 => 1000, _ => 2000 };
                try { await Task.Delay(backoffMs, token); } catch { break; }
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

    private async Task RunSingleConnectionAsync(string? ffmpegPath, string host, int mediaPort, int controlPort, CancellationToken token)
    {
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        _activeAttemptCts = connCts;
        var connToken = connCts.Token;

        try
        {
            // 1. Conecta primeiro no canal de controle (:47999) para autenticar via CHALLENGE -> AUTH/PAIR
            using var ctrlTcp = new TcpClient { NoDelay = true };
            using (var ctrlConnectCts = CancellationTokenSource.CreateLinkedTokenSource(connToken))
            {
                ctrlConnectCts.CancelAfter(4000);
                try
                {
                    await ctrlTcp.ConnectAsync(host, controlPort, ctrlConnectCts.Token);
                }
                catch (OperationCanceledException) when (!connToken.IsCancellationRequested)
                {
                    throw new TimeoutException("Tempo limite de 4s excedido no canal de controle (verifique IP, Wi-Fi ou cabo USB-C).");
                }
            }

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using var ctrlReader = new StreamReader(ctrlTcp.GetStream(), utf8NoBom);
            var ctrlWriter = new StreamWriter(ctrlTcp.GetStream(), utf8NoBom) { AutoFlush = true, NewLine = "\n" };

            var sessionToken = await AuthenticateControlChannelAsync(ctrlReader, ctrlWriter, host, connToken);

            // 2. Agora conecta no canal de mídia (:47989) e envia imediatamente o sessionToken (TYPE_AUTH)
            using var mediaTcp = new TcpClient { NoDelay = true };
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(connToken))
            {
                connectCts.CancelAfter(4000);
                try
                {
                    await mediaTcp.ConnectAsync(host, mediaPort, connectCts.Token);
                }
                catch (OperationCanceledException) when (!connToken.IsCancellationRequested)
                {
                    throw new TimeoutException("Tempo limite de 4s excedido no canal de mídia.");
                }
            }

            mediaTcp.SendBufferSize = SendBufferForMode(_settings.LatencyMode);
            var mediaStream = mediaTcp.GetStream();
            var writer = new LumaFrameWriter(mediaStream);
            writer.WriteAuthToken(sessionToken);
            _activeWriter = writer;
            IsConnected = true;

            Log($"Conectado e autenticado em {host}:{mediaPort} ({_activeTransport})");
            EmitCurrentConnectedState();

            // Tarefa paralela do canal de controle (:47999) já autenticado
            var ctrlTask = Task.Run(() => RunAuthenticatedControlLoopAsync(ctrlReader, ctrlWriter, controlPort, connCts), connToken);

            // Heartbeat contínuo (evita timeout de 12s em telas totalmente estáticas)
            var hbTask = Task.Run(async () =>
            {
                var startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                try
                {
                    while (!connToken.IsCancellationRequested)
                    {
                        await Task.Delay(1000, connToken);
                        var ptsUs = (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1_000_000L / System.Diagnostics.Stopwatch.Frequency;
                        writer.WriteHeartbeat(ptsUs);
                    }
                }
                catch
                {
                    try { connCts.Cancel(); } catch { }
                }
            }, connToken);

            // Áudio WASAPI opcional
            UpdateAudioState();

            // Loop do FFmpeg / DXGI (suporta reinício limpo em trocas ao vivo sem derrubar o socket!)
            uint udpFrameId = 0;
            _udpVerified = false;
            var rawLocalIp = (mediaTcp.Client.LocalEndPoint as System.Net.IPEndPoint)?.Address;
            var localTcpIp = rawLocalIp is { IsIPv4MappedToIPv6: true } ? rawLocalIp.MapToIPv4() : rawLocalIp;
            try
            {
                do
                {
                    _restartRequested = false;
                    var mon = _activeMonitor ?? MonitorEnumerator.GetMonitors().FirstOrDefault();
                    if (mon == null) throw new InvalidOperationException("Nenhum monitor disponível.");

                    mediaTcp.SendBufferSize = SendBufferForMode(_settings.LatencyMode);
                    bool wantUdp = IsUdpFecEnabled();
                    int udpPort = mediaPort == LumaFrameProtocol.DefaultMediaPort
                        ? LumaUdpFec.DefaultUdpPort
                        : mediaPort + 9;
                    using var udpClient = wantUdp ? CreateUdpVideoClient(localTcpIp, host, udpPort) : null;
                    Action<byte[], byte, long>? udpSink = null;
                    if (udpClient != null)
                    {
                        if (_settings.TransportMode == 1)
                        {
                            Log($"Transporte de vídeo: UDP + XOR FEC forçado (:{udpPort}, interface {localTcpIp})");
                        }
                        else
                        {
                            Log($"Transporte de vídeo: Auto (testando UDP :{udpPort} na interface {localTcpIp}; TCP ativo até confirmação)");
                            // Envia sondas UDP leves até o tablet responder UDPOK no canal de controle
                            var probeUdp = udpClient;
                            _ = Task.Run(async () =>
                            {
                                var probe = Encoding.UTF8.GetBytes("LUMADESK_UDP_PROBE");
                                for (int i = 0; i < 6 && !_udpVerified && !connToken.IsCancellationRequested; i++)
                                {
                                    try { probeUdp.Send(probe, probe.Length); } catch { break; }
                                    try { await Task.Delay(500, connToken); } catch { break; }
                                }
                                if (!_udpVerified && !connToken.IsCancellationRequested)
                                {
                                    Log($"UDP :{udpPort} não respondeu em 3s (roteador/firewall bloqueou UDP) — mantendo vídeo fluido em TCP :{mediaPort}.");
                                }
                            }, connToken);
                        }

                        udpSink = (data, flags, ptsUs) =>
                        {
                            if (_settings.TransportMode == 1 || _udpVerified)
                            {
                                var packets = LumaUdpFec.PacketizeFrame(
                                    ++udpFrameId,
                                    data,
                                    flags,
                                    (uint)(ptsUs / 1000L),
                                    enableFec: true);
                                foreach (var pkt in packets)
                                {
                                    try { udpClient.Send(pkt, pkt.Length); }
                                    catch { break; }
                                }
                            }
                            else
                            {
                                writer.WriteFrame(LumaFrameProtocol.TypeVideoFrame, flags, data, ptsUs);
                            }
                        };
                    }
                    else
                    {
                        Log($"Transporte de vídeo: TCP direto (:{mediaPort})");
                    }

                    var preset = _settings.CurrentPreset;
                    var spec = new FfmpegStreamSpec(
                        Monitor: mon,
                        Fps: _settings.Fps,
                        Bitrate: preset.Bitrate,
                        LatencyMode: _settings.LatencyMode,
                        ScalePercent: preset.ScalePercent,
                        Codec: _settings.Codec,
                        CaptureMode: _settings.CaptureMode,
                        EncoderChoice: _settings.EncoderChoice,
                        UseUdpFec: wantUdp);

                    FfmpegRunOutcome outcome = FfmpegRunOutcome.Failed;
                    if (_settings.EngineMode == 0 && _settings.CaptureMode != 2 && _settings.EncoderChoice != 4)
                    {
                        _activeEngineTag = "DXGI-HW";
                        EmitCurrentConnectedState();
                        using var dxgiCts = CancellationTokenSource.CreateLinkedTokenSource(connToken);
                        bool gotFirstFrame = false;
                        var wdTask = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(2500, dxgiCts.Token);
                                if (!gotFirstFrame && !connToken.IsCancellationRequested)
                                {
                                    Log("[DXGI-HW] Watchdog: 0 quadros em 2,5s — alternando automaticamente para FFmpeg (GPU)!");
                                    dxgiCts.Cancel();
                                }
                            }
                            catch { }
                        });

                        outcome = await _dxgiMf.RunOnceAsync(
                            spec,
                            writer,
                            () => _restartRequested,
                            Log,
                            dxgiCts.Token,
                            udpSink,
                            onFirstFrameEmitted: () => gotFirstFrame = true);

                        if (!gotFirstFrame && dxgiCts.IsCancellationRequested && !connToken.IsCancellationRequested)
                        {
                            outcome = FfmpegRunOutcome.Failed;
                        }
                        _activeEngineTag = _dxgiMf.ActiveEncoderLabel;
                    }

                    if (outcome == FfmpegRunOutcome.Failed && !connToken.IsCancellationRequested && !_restartRequested)
                    {
                        if (string.IsNullOrEmpty(ffmpegPath))
                        {
                            Log("Motor nativo DXGI+HW falhou e ffmpeg.exe não está disponível como fallback.");
                            break;
                        }
                        _activeEngineTag = "FFmpeg";
                        EmitCurrentConnectedState();
                        outcome = await _ffmpeg.RunOnceAsync(
                            ffmpegPath,
                            spec,
                            writer,
                            () => _restartRequested,
                            Log,
                            connToken,
                            udpSink);
                        _activeEngineTag = _ffmpeg.ActiveEncoderLabel;
                    }

                    if (outcome == FfmpegRunOutcome.Stopped || outcome == FfmpegRunOutcome.Failed)
                        break;

                } while (!connToken.IsCancellationRequested);
            }
            finally
            {
                try { connCts.Cancel(); } catch { }
                try { await Task.WhenAny(ctrlTask, Task.Delay(300)); } catch { }
                try { await Task.WhenAny(hbTask, Task.Delay(200)); } catch { }
            }
        }
        finally
        {
            if (ReferenceEquals(_activeAttemptCts, connCts)) _activeAttemptCts = null;
        }
    }

    private async Task<string> AuthenticateControlChannelAsync(
        StreamReader reader,
        StreamWriter writer,
        string host,
        CancellationToken token)
    {
        // Sinaliza conexão de controle (evita espera de sonda WHOIS no Android)
        await writer.WriteLineAsync("HELLO");

        string? challengeLine;
        using (var c = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            c.CancelAfter(5000);
            challengeLine = await reader.ReadLineAsync(c.Token);
        }
        if (string.IsNullOrWhiteSpace(challengeLine))
            throw new IOException("Tablet encerrou a conexão antes do desafio de segurança.");

        var cParts = challengeLine.TrimStart('\uFEFF').Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (cParts.Length < 3 || cParts[0] != "CHALLENGE")
            throw new IOException($"Resposta inesperada do tablet: {challengeLine}");

        var tabletId = cParts[1].Trim();
        var serverNonce = cParts[2].Trim();
        var pcName = LumaDesk.Security.LumaAuth.SanitizeField(Environment.MachineName, 40);
        var clientId = _settings.ClientId;

        // 1. Tenta autenticação automática com segredo salvo (sem pedir PIN novamente!)
        if (_settings.TrustedTablets.TryGetValue(tabletId, out var savedSecret) && !string.IsNullOrWhiteSpace(savedSecret))
        {
            var authProof = LumaDesk.Security.LumaAuth.ComputeAuthProof(savedSecret, clientId, tabletId, serverNonce);
            await writer.WriteLineAsync($"AUTH|{clientId}|{pcName}|{authProof}");

            var resp = (await reader.ReadLineAsync(token))?.TrimStart('\uFEFF').Trim() ?? "";
            if (resp.StartsWith("AUTH_OK ", StringComparison.Ordinal))
            {
                Log("Dispositivo reconhecido (pareamento salvo — PIN dispensado).");
                return resp["AUTH_OK ".Length..].Trim();
            }

            // Segredo revogado no tablet: remove localmente e segue para pareamento por PIN
            _settings.TrustedTablets.Remove(tabletId);
            _settings.Save();
            Log("Pareamento revogado no tablet — solicitando novo PIN.");
        }

        // 2. Primeira conexão (ou pareamento revogado): solicita PIN de 6 dígitos
        if (PinProvider == null)
            throw new AuthAbortedException("Pareamento por PIN necessário.");

        string? lastError = null;
        while (!token.IsCancellationRequested)
        {
            EmitState(true, false, $"Aguardando PIN do tablet ({host})...", "");
            var prompt = PinProvider(host, lastError);
            if (!prompt.Confirmed)
            {
                throw new AuthAbortedException("Pareamento cancelado pelo usuário.");
            }

            var pinKey = LumaDesk.Security.LumaAuth.DerivePinKey(prompt.Pin, tabletId, serverNonce);
            var clientNonce = LumaDesk.Security.LumaAuth.GenerateRandomHex(16);
            var pairProof = LumaDesk.Security.LumaAuth.ComputePairProof(pinKey, clientId, clientNonce);
            await writer.WriteLineAsync($"PAIR|{clientId}|{pcName}|{clientNonce}|{pairProof}|{(prompt.Remember ? 1 : 0)}");

            var resp = (await reader.ReadLineAsync(token))?.TrimStart('\uFEFF').Trim() ?? "";
            if (resp.StartsWith("AUTH_OK ", StringComparison.Ordinal))
            {
                if (prompt.Remember)
                {
                    var sharedSecret = LumaDesk.Security.LumaAuth.DeriveSharedSecretHex(
                        pinKey, clientId, tabletId, serverNonce, clientNonce);
                    _settings.TrustedTablets[tabletId] = sharedSecret;
                    _settings.Save();
                    Log("Pareamento salvo — próximas conexões não pedirão PIN.");
                }
                return resp["AUTH_OK ".Length..].Trim();
            }

            if (resp.StartsWith("AUTH_ERR BAD_PIN", StringComparison.Ordinal))
            {
                lastError = "PIN incorreto. Confira o código na tela do tablet e tente novamente.";
                continue;
            }

            if (resp.StartsWith("AUTH_ERR LOCKED", StringComparison.Ordinal))
            {
                throw new AuthAbortedException("Muitas tentativas de PIN incorretas. Aguarde alguns segundos e confira o novo PIN no tablet.");
            }

            throw new AuthAbortedException($"Falha na autenticação ({resp}).");
        }

        throw new OperationCanceledException(token);
    }

    private async Task RunAuthenticatedControlLoopAsync(
        StreamReader reader,
        StreamWriter writer,
        int controlPort,
        CancellationTokenSource connCts)
    {
        var token = connCts.Token;
        try
        {
            lock (_ctrlWriteLock) _controlWriter = writer;

            SendSyncToAndroid();
            Log($"Controle e entrada ativos (:{controlPort})");

            while (!token.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(token);
                if (line == null) break;
                HandleControlLine(line.TrimStart('\uFEFF'));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log($"Canal de controle encerrado: {ex.Message}");
        }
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
                if (int.TryParse(parts[1], out var btnD)) _input.MouseButton(btnD, true);
                break;

            case "MU" when _settings.InputEnabled && parts.Length >= 2:
                if (int.TryParse(parts[1], out var btnU)) _input.MouseButton(btnU, false);
                break;

            case "MW" when _settings.InputEnabled && parts.Length >= 2:
                if (TryFloat(parts[1], out var vDelta))
                {
                    float hDelta = 0f;
                    if (parts.Length >= 3) TryFloat(parts[2], out hDelta);
                    _input.MouseWheel(vDelta, hDelta);
                }
                break;

            case "TCH" when _settings.InputEnabled && mon != null && parts.Length >= 5:
                if (parts[1].Length > 0 && int.TryParse(parts[2], out var slot) &&
                    TryFloat(parts[3], out var tx) && TryFloat(parts[4], out var ty))
                {
                    char touchAction = parts[1][0];
                    _input.InjectTouch(touchAction, slot, mon.X, mon.Y, mon.Width, mon.Height, tx, ty);
                    if (touchAction == 'U' && slot == 0 && _settings.AutoTouchKeyboard)
                    {
                        WindowsTouchKeyboard.ScheduleShowIfTextFocused();
                    }
                }
                break;

            case "OSK" when parts.Length >= 2:
                if (string.Equals(parts[1], "toggle", StringComparison.OrdinalIgnoreCase))
                {
                    WindowsTouchKeyboard.Toggle();
                    Log("Teclado virtual do Windows alternado pelo tablet.");
                }
                else
                {
                    bool enableAutoKb = parts[1] == "1";
                    if (_settings.AutoTouchKeyboard != enableAutoKb)
                    {
                        _settings.AutoTouchKeyboard = enableAutoKb;
                        _settings.Save();
                        RemoteSettingsChanged?.Invoke();
                        SendSyncToAndroid();
                        Log($"Teclado automático ao tocar: {(enableAutoKb ? "ATIVADO" : "DESATIVADO")}");
                    }
                }
                break;

            case "PEN" when _settings.InputEnabled && mon != null && parts.Length >= 8:
                if (parts[1].Length > 0 &&
                    TryFloat(parts[2], out var px) && TryFloat(parts[3], out var py) &&
                    TryFloat(parts[4], out var pressure) &&
                    int.TryParse(parts[5], out var tiltX) && int.TryParse(parts[6], out var tiltY) &&
                    int.TryParse(parts[7], out var flags))
                {
                    _input.InjectPen(parts[1][0], mon.X, mon.Y, mon.Width, mon.Height, px, py, pressure, tiltX, tiltY, flags);
                }
                break;

            case "KD" when _settings.InputEnabled && parts.Length >= 2:
                if (int.TryParse(parts[1], out var vkD)) _input.KeyEvent(vkD, true);
                break;

            case "KU" when _settings.InputEnabled && parts.Length >= 2:
                if (int.TryParse(parts[1], out var vkU)) _input.KeyEvent(vkU, false);
                break;

            case "TXT" when _settings.InputEnabled && parts.Length >= 2:
                if (int.TryParse(parts[1], out var cp)) _input.UnicodeText(cp);
                break;

            case "REL":
                _input.ReleaseAll();
                break;

            case "CFG" when parts.Length >= 5:
                if (int.TryParse(parts[1], out var newFps) &&
                    int.TryParse(parts[3], out var newLat) &&
                    int.TryParse(parts[4], out var newScale))
                {
                    _settings.Fps = newFps;
                    _settings.LatencyMode = Math.Clamp(newLat, 0, 2);
                    var matchedIdx = Array.FindIndex(AppSettings.QualityPresets,
                        p => string.Equals(p.Bitrate, parts[2], StringComparison.OrdinalIgnoreCase) && p.ScalePercent == newScale);
                    if (matchedIdx >= 0) _settings.QualityIndex = matchedIdx;
                    if (parts.Length >= 6)
                        _settings.Codec = string.Equals(parts[5], "hevc", StringComparison.OrdinalIgnoreCase) ? "hevc" : "h264";
                    _settings.Save();
                    Log($"Ajuste ao vivo do tablet: {newFps} FPS • {parts[2]} • {_settings.Codec.ToUpperInvariant()}");
                    RemoteSettingsChanged?.Invoke();
                    SendSyncToAndroid();
                    EmitCurrentConnectedState();
                    RequestEncoderRestart();
                }
                break;

            case "AUD" when parts.Length >= 2:
                bool enableAudio = parts[1] == "1";
                if (_settings.AudioEnabled != enableAudio)
                {
                    _settings.AudioEnabled = enableAudio;
                    _settings.Save();
                    UpdateAudioState();
                    RemoteSettingsChanged?.Invoke();
                    EmitCurrentConnectedState();
                }
                break;

            case "IDR":
                _dxgiMf.RequestImmediateIdr();
                Log("Tablet solicitou keyframe (IDR instantâneo no motor nativo).");
                break;

            case "UDPOK":
                if (!_udpVerified)
                {
                    _udpVerified = true;
                    Log("UDP :47998 confirmado pelo tablet — ativando UDP+FEC ao vivo!");
                    EmitCurrentConnectedState();
                }
                break;

            case "PING" when parts.Length >= 2:
                SendControlLine($"PONG {parts[1]}");
                break;
        }
    }

    private void UpdateAudioState()
    {
        var writer = _activeWriter;
        if (IsConnected && _settings.AudioEnabled && writer != null)
        {
            _audio.Start(writer, _settings.AudioDeviceId, Log);
        }
        else
        {
            _audio.Stop();
        }
    }

    public void NotifySettingsSync()
    {
        if (IsConnected) SendSyncToAndroid();
    }

    private void SendSyncToAndroid()
    {
        var p = _settings.CurrentPreset;
        SendControlLine($"SYNC {_settings.Fps} {p.Bitrate} {_settings.LatencyMode} {p.ScalePercent} {_settings.Codec} {(_settings.AudioEnabled ? 1 : 0)} {(_settings.AutoTouchKeyboard ? 1 : 0)}");
    }

    private void SendControlLine(string line)
    {
        lock (_ctrlWriteLock)
        {
            try { _controlWriter?.WriteLine(line); } catch { }
        }
    }

    private bool IsUdpFecEnabled() =>
        _settings.TransportMode == 1 ||
        (_settings.TransportMode == 0 && !_activeTransport.Contains("USB", StringComparison.OrdinalIgnoreCase));

    private static UdpClient? CreateUdpVideoClient(System.Net.IPAddress? localIp, string host, int udpPort)
    {
        try
        {
            var udp = localIp != null && localIp.AddressFamily == AddressFamily.InterNetwork
                ? new UdpClient(new System.Net.IPEndPoint(localIp, 0))
                : new UdpClient();
            udp.Client.SendBufferSize = 2 * 1024 * 1024;
            udp.Connect(host, udpPort);
            return udp;
        }
        catch
        {
            return null;
        }
    }

    private void EmitCurrentConnectedState()
    {
        var codec = _settings.Codec.Equals("hevc", StringComparison.OrdinalIgnoreCase) ? "HEVC" : "H.264";
        var enc = _activeEngineTag != "—" ? _activeEngineTag : _ffmpeg.ActiveEncoderLabel;
        var proto = (_settings.TransportMode == 1 || (IsUdpFecEnabled() && _udpVerified)) ? "UDP+FEC" : "TCP";
        var audio = _settings.AudioEnabled ? " • Áudio" : "";
        var telemetry = $"{_settings.Fps} FPS • {codec} • {enc} • {proto} ({_activeTransport}){audio}";
        EmitState(true, true, $"Transmitindo para {_activeHost}", telemetry);
    }

    private void EmitState(bool active, bool connected, string status, string telemetry) =>
        StateChanged?.Invoke(new SessionSnapshot(active, connected, status, telemetry, _settings.AudioEnabled));

    private void Log(string msg) => LogLine?.Invoke($"[{DateTime.Now:HH:mm:ss}] {msg}");

    private static bool TryFloat(string s, out float value) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static int SendBufferForMode(int mode) => mode switch
    {
        0 => 256 * 1024,
        1 => 384 * 1024,
        _ => 512 * 1024
    };

    public void Dispose()
    {
        StopSession();
        _audio.Dispose();
        _input.Dispose();
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;

namespace WinKSinkSender;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class MonitorItem
{
    public int Index { get; init; }
    public Screen Screen { get; init; } = Screen.PrimaryScreen!;
    public override string ToString()
    {
        var tag = Screen.Primary ? "Principal" : "Secundário / Virtual";
        return $"Monitor {Index + 1} ({tag}) — {Screen.Bounds.Width}x{Screen.Bounds.Height} @ ({Screen.Bounds.X},{Screen.Bounds.Y})";
    }
}

internal sealed class MainForm : Form
{
    private readonly ComboBox _monitorBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 440 };
    private readonly TextBox _ipBox = new() { Width = 175, Text = "192.168.0.100" };
    private readonly NumericUpDown _portBox = new() { Minimum = 1, Maximum = 65535, Value = 9000, Width = 75 };
    private readonly Button _usbBtn = new() { Text = "USB-C", Width = 70, Height = 26 };
    private readonly ComboBox _captureBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 };
    private readonly ComboBox _fpsBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
    private readonly ComboBox _bitrateBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 75 };
    private readonly ComboBox _scaleBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly ComboBox _latencyBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly ComboBox _encoderBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly CheckBox _inputCheck = new() { Text = "Aceitar mouse/teclado/capa do tablet", Checked = true, AutoSize = true, ForeColor = Color.White };
    private readonly Button _toggleBtn = new() { Text = "Iniciar transmissão", Width = 200, Height = 38 };
    private readonly Button _refreshBtn = new() { Text = "Atualizar monitores", Width = 150, Height = 32 };
    private readonly Label _statusLabel = new() { AutoSize = true, Text = "Pronto (sem necessidade de ADM)" };
    private readonly TextBox _logBox = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        Font = new Font("Consolas", 9f),
        BackColor = Color.FromArgb(14, 17, 22),
        ForeColor = Color.FromArgb(165, 177, 194)
    };

    private CancellationTokenSource? _cts;
    private Process? _ffmpegProcess;
    private volatile bool _restartRequested;
    private int _currentFps = 60;
    private string _currentBitrate = "10M";
    private int _currentLatencyMode = 0; // 0=Zero, 1=Equilibrado, 2=Estável
    private int _currentScalePercent = 100;
    private readonly string _configPath = Path.Combine(AppContext.BaseDirectory, "last-ip.txt");

    public MainForm()
    {
        Text = "Win+K Sink Sender — Qualidade, Controles & Zero Latência (Zero ADM)";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(640, 540);
        Size = new Size(660, 560);
        BackColor = Color.FromArgb(20, 24, 31);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);

        LoadSavedIp();

        _captureBox.Items.AddRange(new object[]
        {
            "DXGI (ddagrab — ideal p/ spacedesk)",
            "GDI (gdigrab — ideal p/ HDMI)"
        });
        _captureBox.SelectedIndex = 1; // GDI como fallback seguro; usuário pode escolher DXGI para virtual

        _fpsBox.Items.AddRange(new object[] { 60, 30, 90, 120 });
        _fpsBox.SelectedIndex = 0;

        _bitrateBox.Items.AddRange(new object[] { "10M", "6M", "14M", "20M", "4M" });
        _bitrateBox.SelectedIndex = 0;

        _scaleBox.Items.AddRange(new object[] { "100%", "85%", "75%", "50%" });
        _scaleBox.SelectedIndex = 0;

        _latencyBox.Items.AddRange(new object[]
        {
            "Zero (Sem buffer / Direto)",
            "Equilibrado (64 KB)",
            "Estável (192 KB)"
        });
        _latencyBox.SelectedIndex = 0;

        _encoderBox.Items.AddRange(new object[]
        {
            "Auto (HW → CPU)",
            "libx264 (CPU Ultrafast)",
            "h264_nvenc (NVIDIA)",
            "h264_qsv (Intel)",
            "h264_amf (AMD)"
        });
        _encoderBox.SelectedIndex = 0;

        _usbBtn.BackColor = Color.FromArgb(35, 134, 54);
        _usbBtn.ForeColor = Color.White;
        _usbBtn.FlatStyle = FlatStyle.Flat;
        _usbBtn.FlatAppearance.BorderSize = 0;
        _usbBtn.Click += (_, _) => SetupUsbMode();

        _toggleBtn.BackColor = Color.FromArgb(47, 129, 247);
        _toggleBtn.ForeColor = Color.White;
        _toggleBtn.FlatStyle = FlatStyle.Flat;
        _toggleBtn.FlatAppearance.BorderSize = 0;
        _toggleBtn.Click += async (_, _) => await ToggleStreamingAsync();

        _refreshBtn.BackColor = Color.FromArgb(35, 42, 54);
        _refreshBtn.ForeColor = Color.White;
        _refreshBtn.FlatStyle = FlatStyle.Flat;
        _refreshBtn.Click += (_, _) => LoadMonitors();

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(16),
            ColumnCount = 2,
            RowCount = 8
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        layout.Controls.Add(new Label { Text = "Monitor:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        layout.Controls.Add(_monitorBox, 1, 0);

        layout.Controls.Add(new Label { Text = "Captura:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        layout.Controls.Add(_captureBox, 1, 1);

        layout.Controls.Add(new Label { Text = "IP do Tablet:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        var ipRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        ipRow.Controls.Add(_ipBox);
        ipRow.Controls.Add(new Label { Text = "Porta:", AutoSize = true, Padding = new Padding(6, 5, 0, 0) });
        ipRow.Controls.Add(_portBox);
        ipRow.Controls.Add(_usbBtn);
        layout.Controls.Add(ipRow, 1, 2);

        layout.Controls.Add(new Label { Text = "Qualidade:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        var qualRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        qualRow.Controls.Add(new Label { Text = "FPS", AutoSize = true, Padding = new Padding(0, 5, 2, 0) });
        qualRow.Controls.Add(_fpsBox);
        qualRow.Controls.Add(new Label { Text = "Bitrate", AutoSize = true, Padding = new Padding(8, 5, 2, 0) });
        qualRow.Controls.Add(_bitrateBox);
        qualRow.Controls.Add(new Label { Text = "Escala", AutoSize = true, Padding = new Padding(8, 5, 2, 0) });
        qualRow.Controls.Add(_scaleBox);
        layout.Controls.Add(qualRow, 1, 3);

        layout.Controls.Add(new Label { Text = "Latência:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 4);
        layout.Controls.Add(_latencyBox, 1, 4);

        layout.Controls.Add(new Label { Text = "Encoder:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 5);
        layout.Controls.Add(_encoderBox, 1, 5);

        layout.Controls.Add(new Label { Text = "Controles:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 6);
        layout.Controls.Add(_inputCheck, 1, 6);

        var btnRow = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        btnRow.Controls.Add(_toggleBtn);
        btnRow.Controls.Add(_refreshBtn);
        layout.Controls.Add(btnRow, 1, 7);

        var statusPanel = new Panel { Dock = DockStyle.Top, Height = 28, Padding = new Padding(16, 2, 16, 2) };
        _statusLabel.ForeColor = Color.FromArgb(63, 185, 80);
        statusPanel.Controls.Add(_statusLabel);

        var logContainer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 6, 16, 16) };
        logContainer.Controls.Add(_logBox);

        Controls.Add(logContainer);
        Controls.Add(statusPanel);
        Controls.Add(layout);

        LoadMonitors();
        FormClosing += (_, _) => StopStreaming();
    }

    private void SetupUsbMode()
    {
        var port = (int)_portBox.Value;
        _ipBox.Text = "127.0.0.1";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "adb",
                Arguments = $"reverse tcp:{port} tcp:{port} && adb reverse tcp:{port + 1} tcp:{port + 1}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc != null)
            {
                proc.WaitForExit(3000);
                if (proc.ExitCode == 0)
                {
                    Log($"USB-C pronto! adb reverse nas portas {port} e {port + 1} OK.");
                    SetStatus("USB-C pronto (127.0.0.1)", Color.FromArgb(63, 185, 80));
                    return;
                }
            }
        }
        catch { }

        Log($"Dica USB-C sem adb: ative 'Ancoragem USB' no tablet e use o IP mostrado no app!");
        SetStatus("IP=127.0.0.1 (ou use Ancoragem USB)", Color.FromArgb(227, 179, 65));
    }

    private void LoadSavedIp()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var saved = File.ReadAllText(_configPath).Trim();
                if (!string.IsNullOrWhiteSpace(saved)) _ipBox.Text = saved;
            }
        }
        catch { }
    }

    private void SaveIp(string ip)
    {
        try { File.WriteAllText(_configPath, ip); } catch { }
    }

    private void LoadMonitors()
    {
        _monitorBox.Items.Clear();
        var screens = Screen.AllScreens;
        int preferredIndex = 0;

        for (int i = 0; i < screens.Length; i++)
        {
            _monitorBox.Items.Add(new MonitorItem { Index = i, Screen = screens[i] });
            if (!screens[i].Primary && preferredIndex == 0)
            {
                preferredIndex = i;
            }
        }

        if (_monitorBox.Items.Count > 0) _monitorBox.SelectedIndex = preferredIndex;
        Log($"Monitores detectados: {screens.Length}. Selecionado: Monitor {preferredIndex + 1}.");
    }

    private async Task ToggleStreamingAsync()
    {
        if (_cts != null)
        {
            StopStreaming();
            return;
        }

        if (_monitorBox.SelectedItem is not MonitorItem monitor)
        {
            MessageBox.Show("Selecione um monitor primeiro.", "Win+K Sink Sender");
            return;
        }

        var ip = _ipBox.Text.Trim();
        var port = (int)_portBox.Value;
        _currentFps = (int)(_fpsBox.SelectedItem ?? 60);
        _currentBitrate = _bitrateBox.SelectedItem?.ToString() ?? "10M";
        _currentLatencyMode = _latencyBox.SelectedIndex;
        _currentScalePercent = int.Parse((_scaleBox.SelectedItem?.ToString() ?? "100%").TrimEnd('%'));
        var encoderChoice = _encoderBox.SelectedIndex;
        var useDxgi = _captureBox.SelectedIndex == 0;

        var ffmpegPath = FindFfmpeg();
        if (ffmpegPath == null)
        {
            MessageBox.Show("ffmpeg.exe não encontrado na pasta do WinKSinkSender.exe.", "ffmpeg.exe ausente");
            return;
        }

        SaveIp(ip);
        _cts = new CancellationTokenSource();
        _toggleBtn.Text = "Parar transmissão";
        _toggleBtn.BackColor = Color.FromArgb(217, 63, 60);
        SetStatus($"Conectando em {ip}:{port}...", Color.FromArgb(227, 179, 65));

        var token = _cts.Token;
        _ = Task.Run(() => RunControlLoop(monitor.Screen.Bounds, ip, port + 1, token), token);
        _ = Task.Run(() => RunStreamLoop(ffmpegPath, monitor, ip, port, encoderChoice, useDxgi, token), token);
        await Task.CompletedTask;
    }

    private void RunControlLoop(Rectangle bounds, string ip, int controlPort, CancellationToken token)
    {
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            tcp.Connect(ip, controlPort);
            Log($"Canal de controles conectado (:{controlPort}) — mouse, toque e teclado ativos!");
            using var reader = new StreamReader(tcp.GetStream());

            while (!token.IsCancellationRequested)
            {
                var line = reader.ReadLine();
                if (line == null) break;
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                switch (parts[0])
                {
                    case "MM" when _inputCheck.Checked && parts.Length >= 3:
                        if (float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var nx) &&
                            float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ny))
                        {
                            Win32Input.MoveMouseAbsolute(bounds, nx, ny);
                        }
                        break;
                    case "MD" when _inputCheck.Checked && parts.Length >= 2:
                        if (int.TryParse(parts[1], out var btnDown)) Win32Input.MouseButton(btnDown, true);
                        break;
                    case "MU" when _inputCheck.Checked && parts.Length >= 2:
                        if (int.TryParse(parts[1], out var btnUp)) Win32Input.MouseButton(btnUp, false);
                        break;
                    case "MW" when _inputCheck.Checked && parts.Length >= 2:
                        if (float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var delta))
                        {
                            Win32Input.MouseWheel(delta);
                        }
                        break;
                    case "KD" when _inputCheck.Checked && parts.Length >= 2:
                        if (int.TryParse(parts[1], out var vkDown)) Win32Input.KeyEvent(vkDown, true);
                        break;
                    case "KU" when _inputCheck.Checked && parts.Length >= 2:
                        if (int.TryParse(parts[1], out var vkUp)) Win32Input.KeyEvent(vkUp, false);
                        break;
                    case "CFG" when parts.Length >= 5:
                        if (int.TryParse(parts[1], out var newFps) &&
                            int.TryParse(parts[3], out var newLat) &&
                            int.TryParse(parts[4], out var newScale))
                        {
                            _currentFps = newFps;
                            _currentBitrate = parts[2];
                            _currentLatencyMode = newLat;
                            _currentScalePercent = newScale;
                            Log($"Config ao vivo do tablet: {newFps} FPS | {parts[2]} | Latência={newLat} | Escala={newScale}%");
                            _restartRequested = true;
                            try { if (_ffmpegProcess is { HasExited: false }) _ffmpegProcess.Kill(true); } catch { }
                        }
                        break;
                }
            }
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log($"Canal de controle indisponível: {ex.Message}");
        }
    }

    private void RunStreamLoop(
        string ffmpegPath,
        MonitorItem monitor,
        string ip,
        int port,
        int encoderChoice,
        bool useDxgi,
        CancellationToken token)
    {
        try
        {
            var encoder = ResolveEncoder(ffmpegPath, encoderChoice);
            int sendBuf = _currentLatencyMode switch
            {
                0 => 32 * 1024,
                1 => 64 * 1024,
                _ => 192 * 1024
            };

            using var tcp = new TcpClient { NoDelay = true, SendBufferSize = sendBuf };
            tcp.Connect(ip, port);
            using var netStream = tcp.GetStream();

            do
            {
                _restartRequested = false;
                var modeName = _currentLatencyMode switch { 0 => "Zero", 1 => "Equilibrado", _ => "Estável" };
                sendBuf = _currentLatencyMode switch { 0 => 32 * 1024, 1 => 64 * 1024, _ => 192 * 1024 };
                tcp.SendBufferSize = sendBuf;

                var args = BuildFfmpegArgs(monitor, _currentFps, _currentBitrate, _currentLatencyMode, _currentScalePercent, encoder, useDxgi);
                SetStatus($"Transmitindo {_currentFps} FPS • {_currentBitrate} • {_currentScalePercent}% • Latência: {modeName}", Color.FromArgb(63, 185, 80));
                Log($"Iniciando FFmpeg ({encoder}, {modeName}, {sendBuf / 1024}KB)...");

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                var proc = Process.Start(psi) ?? throw new InvalidOperationException("Falha ao iniciar ffmpeg.exe");
                _ffmpegProcess = proc;

                var stdout = proc.StandardOutput.BaseStream;
                var buffer = new byte[_currentLatencyMode == 0 ? 4096 : 8192];
                while (!token.IsCancellationRequested && !_restartRequested)
                {
                    int read = stdout.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    netStream.Write(buffer, 0, read);
                }

                try { if (!proc.HasExited) proc.Kill(true); } catch { }
                proc.Dispose();
                _ffmpegProcess = null;
            } while (!token.IsCancellationRequested && _restartRequested);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            Log($"ERRO: {ex.Message}");
            SetStatus($"Erro: {ex.Message}", Color.FromArgb(255, 123, 114));
        }
        finally
        {
            BeginInvoke(() => StopStreaming());
        }
    }

    private string BuildFfmpegArgs(
        MonitorItem monitor,
        int fps,
        string bitrate,
        int latencyMode,
        int scalePercent,
        string encoder,
        bool useDxgi)
    {
        var bounds = monitor.Screen.Bounds;
        int w = bounds.Width & ~1;
        int h = bounds.Height & ~1;
        int outW = ((int)(w * (scalePercent / 100.0))) & ~1;
        int outH = ((int)(h * (scalePercent / 100.0))) & ~1;
        int gop = latencyMode switch { 0 => 15, 1 => 30, _ => 60 };

        var encoderArgs = encoder switch
        {
            "h264_nvenc" => $"-c:v h264_nvenc -preset p1 -tune ull -zerolatency 1 -delay 0 -rc cbr -b:v {bitrate} -maxrate {bitrate} -bufsize {bitrate} -bf 0 -g {gop}",
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -low_power 1 -async_depth 1 -b:v {bitrate} -maxrate {bitrate} -bf 0 -g {gop}",
            "h264_amf" => $"-c:v h264_amf -usage ultralowlatency -rc cbr -b:v {bitrate} -maxrate {bitrate} -bf 0 -g {gop}",
            _ => $"-c:v libx264 -preset ultrafast -tune zerolatency -x264-params \"sliced-threads=1:rc-lookahead=0:sync-lookahead=0:ref=1:bframes=0:scenecut=0:repeat-headers=1\" -b:v {bitrate} -maxrate {bitrate} -bufsize {bitrate} -bf 0 -g {gop}"
        };

        var scaleFilter = scalePercent < 100 ? $"scale={outW}:{outH}," : "";
        var commonOut = "-flush_packets 1 -max_delay 0 -f h264 -";

        if (useDxgi)
        {
            return $"-hide_banner -fflags nobuffer+flush_packets -flags low_delay -avioflags direct -probesize 32 -analyzeduration 0 " +
                   $"-f lavfi -i ddagrab=output_idx={monitor.Index}:framerate={fps}:draw_mouse=1 " +
                   $"-vf hwdownload,format=bgra,{scaleFilter}format=yuv420p {encoderArgs} {commonOut}";
        }

        return $"-hide_banner -fflags nobuffer+flush_packets -flags low_delay -avioflags direct -probesize 32 -analyzeduration 0 " +
               $"-f gdigrab -framerate {fps} -offset_x {bounds.X} -offset_y {bounds.Y} -video_size {w}x{h} -draw_mouse 1 -i desktop " +
               $"-vf {scaleFilter}format=yuv420p {encoderArgs} {commonOut}";
    }

    private string ResolveEncoder(string ffmpegPath, int choice) => choice switch
    {
        1 => "libx264",
        2 => "h264_nvenc",
        3 => "h264_qsv",
        4 => "h264_amf",
        _ => ProbeBestHardwareEncoder(ffmpegPath)
    };

    private string ProbeBestHardwareEncoder(string ffmpegPath)
    {
        foreach (var candidate in new[] { "h264_nvenc", "h264_qsv", "h264_amf" })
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
                if (p != null && p.WaitForExit(3000) && p.ExitCode == 0) return candidate;
            }
            catch { }
        }
        return "libx264";
    }

    private static string? FindFfmpeg()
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

    private void StopStreaming()
    {
        var cts = _cts;
        _cts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        var proc = _ffmpegProcess;
        _ffmpegProcess = null;
        if (proc != null)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            proc.Dispose();
        }
        _toggleBtn.Text = "Iniciar transmissão";
        _toggleBtn.BackColor = Color.FromArgb(47, 129, 247);
        SetStatus("Pronto (sem necessidade de ADM)", Color.FromArgb(63, 185, 80));
    }

    private void SetStatus(string text, Color color)
    {
        if (InvokeRequired) { BeginInvoke(() => SetStatus(text, color)); return; }
        _statusLabel.Text = text;
        _statusLabel.ForeColor = color;
    }

    private void Log(string line)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(line)); return; }
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
    }
}

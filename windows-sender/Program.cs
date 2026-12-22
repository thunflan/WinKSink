using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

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
    private readonly TextBox _ipBox = new() { Width = 220, Text = "192.168.0.100" };
    private readonly NumericUpDown _portBox = new() { Minimum = 1, Maximum = 65535, Value = 9000, Width = 90 };
    private readonly ComboBox _fpsBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly ComboBox _bitrateBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly ComboBox _encoderBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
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
    private Task? _streamTask;
    private Process? _ffmpegProcess;
    private readonly string _configPath = Path.Combine(AppContext.BaseDirectory, "last-ip.txt");

    public MainForm()
    {
        Text = "Win+K Sink Sender — Monitor Colorido (Zero ADM)";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(560, 440);
        Size = new Size(600, 470);
        BackColor = Color.FromArgb(20, 24, 31);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);

        LoadSavedIp();

        _fpsBox.Items.AddRange(new object[] { 60, 30, 90, 120 });
        _fpsBox.SelectedIndex = 0;

        _bitrateBox.Items.AddRange(new object[] { "12M", "8M", "18M", "25M", "6M" });
        _bitrateBox.SelectedIndex = 0;

        _encoderBox.Items.AddRange(new object[]
        {
            "Auto (HW → CPU)",
            "libx264 (CPU Ultrafast)",
            "h264_nvenc (NVIDIA)",
            "h264_qsv (Intel)",
            "h264_amf (AMD)"
        });
        _encoderBox.SelectedIndex = 0;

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
            RowCount = 5
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        layout.Controls.Add(new Label { Text = "Monitor:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        var monRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        monRow.Controls.Add(_monitorBox);
        layout.Controls.Add(monRow, 1, 0);

        layout.Controls.Add(new Label { Text = "IP do Tablet:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        var ipRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        ipRow.Controls.Add(_ipBox);
        ipRow.Controls.Add(new Label { Text = "Porta:", AutoSize = true, Padding = new Padding(8, 5, 0, 0) });
        ipRow.Controls.Add(_portBox);
        layout.Controls.Add(ipRow, 1, 1);

        layout.Controls.Add(new Label { Text = "FPS / Bitrate:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        var qualRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        qualRow.Controls.Add(_fpsBox);
        qualRow.Controls.Add(_bitrateBox);
        layout.Controls.Add(qualRow, 1, 2);

        layout.Controls.Add(new Label { Text = "Encoder:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        layout.Controls.Add(_encoderBox, 1, 3);

        var btnRow = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        btnRow.Controls.Add(_toggleBtn);
        btnRow.Controls.Add(_refreshBtn);
        layout.Controls.Add(btnRow, 1, 4);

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

        if (_monitorBox.Items.Count > 0)
        {
            _monitorBox.SelectedIndex = preferredIndex;
        }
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
        var fps = (int)(_fpsBox.SelectedItem ?? 60);
        var bitrate = _bitrateBox.SelectedItem?.ToString() ?? "12M";
        var encoderChoice = _encoderBox.SelectedIndex;

        if (string.IsNullOrWhiteSpace(ip))
        {
            MessageBox.Show("Digite o IP mostrado na tela do tablet.", "Win+K Sink Sender");
            return;
        }

        var ffmpegPath = FindFfmpeg();
        if (ffmpegPath == null)
        {
            MessageBox.Show(
                "ffmpeg.exe não encontrado na mesma pasta do WinKSinkSender.exe.\n" +
                "Extraia o .zip completo baixado do GitHub Actions.",
                "ffmpeg.exe ausente",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning
            );
            return;
        }

        SaveIp(ip);
        _cts = new CancellationTokenSource();
        _toggleBtn.Text = "Parar transmissão";
        _toggleBtn.BackColor = Color.FromArgb(217, 63, 60);
        SetStatus($"Conectando em {ip}:{port}...", Color.FromArgb(227, 179, 65));

        var token = _cts.Token;
        _streamTask = Task.Run(() => RunStreamLoop(ffmpegPath, monitor, ip, port, fps, bitrate, encoderChoice, token), token);
        await Task.CompletedTask;
    }

    private void RunStreamLoop(
        string ffmpegPath,
        MonitorItem monitor,
        string ip,
        int port,
        int fps,
        string bitrate,
        int encoderChoice,
        CancellationToken token)
    {
        try
        {
            var encoder = ResolveEncoder(ffmpegPath, encoderChoice);
            Log($"Encoder escolhido: {encoder}");

            using var tcp = new TcpClient { NoDelay = true, SendBufferSize = 512 * 1024 };
            tcp.Connect(ip, port);
            Log($"Conectado ao tablet em {ip}:{port} (TCP_NODELAY ativo)");
            SetStatus($"Transmitindo {monitor.Screen.Bounds.Width}x{monitor.Screen.Bounds.Height} @ {fps} FPS ({encoder})", Color.FromArgb(63, 185, 80));

            using var netStream = tcp.GetStream();

            var args = BuildFfmpegArgs(monitor.Screen.Bounds, fps, bitrate, encoder);
            Log($"FFmpeg: {args}");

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

            _ = Task.Run(() =>
            {
                try
                {
                    while (!proc.StandardError.EndOfStream)
                    {
                        var line = proc.StandardError.ReadLine();
                        if (!string.IsNullOrWhiteSpace(line) &&
                            (line.Contains("Error") || line.Contains("error") || line.Contains("failed")))
                        {
                            Log("[ffmpeg] " + line);
                        }
                    }
                }
                catch { }
            }, token);

            var stdout = proc.StandardOutput.BaseStream;
            var buffer = new byte[32 * 1024];
            while (!token.IsCancellationRequested)
            {
                int read = stdout.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                netStream.Write(buffer, 0, read);
            }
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

    private string BuildFfmpegArgs(Rectangle bounds, int fps, string bitrate, string encoder)
    {
        // Garante largura/altura pares exigidas pelo H.264 yuv420p
        int w = bounds.Width & ~1;
        int h = bounds.Height & ~1;

        var encoderArgs = encoder switch
        {
            "h264_nvenc" => $"-c:v h264_nvenc -preset p1 -tune ull -zerolatency 1 -rc cbr -b:v {bitrate} -maxrate {bitrate} -bufsize {bitrate} -bf 0 -g {fps}",
            "h264_qsv" => $"-c:v h264_qsv -preset veryfast -low_power 1 -b:v {bitrate} -maxrate {bitrate} -bf 0 -g {fps}",
            "h264_amf" => $"-c:v h264_amf -usage ultralowlatency -rc cbr -b:v {bitrate} -maxrate {bitrate} -bf 0 -g {fps}",
            _ => $"-c:v libx264 -preset ultrafast -tune zerolatency -b:v {bitrate} -maxrate {bitrate} -bufsize {bitrate} -bf 0 -g {fps}"
        };

        // gdigrab captura em cores reais usando as coordenadas exatas do monitor virtual (ex.: spacedesk Display 2)
        return $"-fflags nobuffer -flags low_delay -f gdigrab -framerate {fps} -offset_x {bounds.X} -offset_y {bounds.Y} -video_size {w}x{h} -draw_mouse 1 -i desktop -vf format=yuv420p {encoderArgs} -f h264 -";
    }

    private string ResolveEncoder(string ffmpegPath, int choice)
    {
        return choice switch
        {
            1 => "libx264",
            2 => "h264_nvenc",
            3 => "h264_qsv",
            4 => "h264_amf",
            _ => ProbeBestHardwareEncoder(ffmpegPath)
        };
    }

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
                if (p != null && p.WaitForExit(3000) && p.ExitCode == 0)
                {
                    return candidate;
                }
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
        if (InvokeRequired)
        {
            BeginInvoke(() => SetStatus(text, color));
            return;
        }
        _statusLabel.Text = text;
        _statusLabel.ForeColor = color;
    }

    private void Log(string line)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => Log(line));
            return;
        }
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
    }
}

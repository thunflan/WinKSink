using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LumaDesk.Desktop.Config;
using LumaDesk.Desktop.Display;
using LumaDesk.Desktop.Streaming;
using LumaDesk.Desktop.Update;
using LumaDesk.Network;
using LumaDesk.Protocol;

namespace LumaDesk.Desktop.Ui;

public sealed class MainWindow : Window
{
    private readonly DesktopSettings _settings;
    private readonly TabletDiscoveryService _discovery = new();
    private readonly DesktopStreamingCoordinator _coordinator;

    private List<DesktopMonitor> _monitors = [];
    private TabletEndpoint? _selectedTablet;
    private DesktopUpdateInfo? _pendingUpdate;
    private bool _userManuallyDisconnected;
    private bool _suppressEvents;

    private readonly TextBlock _tabletTitle = new() { FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
    private readonly TextBlock _tabletSub = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#94A3B8")) };
    private readonly ComboBox _tabletPicker = new() { IsVisible = false };
    private readonly TextBox _ipBox = new() { Watermark = "IP do tablet (ex.: 192.168.1.50)" };
    private readonly ComboBox _monitorCombo = new();
    private readonly ComboBox _qualityCombo = new();
    private readonly ComboBox _fpsCombo = new();
    private readonly ComboBox _codecCombo = new();
    private readonly ComboBox _languageCombo = new();
    private readonly CheckBox _autoConnectCheck = new() { Content = "Auto-connect (paired)" };
    private readonly Button _heroBtn = new()
    {
        Content = "Waiting for tablet...",
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        Padding = new Thickness(0, 11),
        FontWeight = FontWeight.SemiBold
    };
    private readonly TextBlock _telemetryText = new()
    {
        FontSize = 11.5,
        Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
        HorizontalAlignment = HorizontalAlignment.Center
    };
    private readonly TextBox _logBox = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        Height = 110,
        FontSize = 11,
        Background = new SolidColorBrush(Color.Parse("#0B0F17")),
        Foreground = new SolidColorBrush(Color.Parse("#94A3B8"))
    };
    private readonly Border _updateBanner;
    private readonly TextBlock _updateText = new() { FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#22D3EE")), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _updateBtn = new() { Content = "Update", Padding = new Thickness(12, 5) };

    public MainWindow()
    {
        _settings = DesktopSettings.Load();
        LumaDesk.Localization.L10n.SetLanguage(_settings.Language);
        _coordinator = new DesktopStreamingCoordinator(_settings);

        var osName = OperatingSystem.IsMacOS() ? "macOS" : "Linux";
        Title = $"LumaDesk ({osName})";
        Width = 480;
        MaxHeight = 720;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.Parse("#0B0F17"));

        var updGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        updGrid.Children.Add(_updateText);
        Grid.SetColumn(_updateBtn, 1);
        updGrid.Children.Add(_updateBtn);
        _updateBtn.Click += async (_, _) => await ApplyUpdateAsync();
        _updateBanner = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#112633")),
            BorderBrush = new SolidColorBrush(Color.Parse("#22D3EE")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8),
            IsVisible = false,
            Child = updGrid
        };

        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = BuildLayout(osName)
        };
        PopulateOptions();
        LoadMonitors();
        SyncUi();

        _discovery.DevicesUpdated += list => Dispatcher.UIThread.Post(() => OnDevicesUpdated(list));
        _coordinator.StateChanged += snap => Dispatcher.UIThread.Post(() => OnStateChanged(snap));
        _coordinator.LogLine += line => Dispatcher.UIThread.Post(() => AppendLog(line));
        _coordinator.RemoteSettingsChanged += () => Dispatcher.UIThread.Post(SyncUi);
        _coordinator.PinProviderAsync = async (host, err) =>
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dlg = new PinDialog(_selectedTablet?.DeviceName ?? host, err);
                await dlg.ShowDialog(this);
                var r = dlg.BuildResult();
                return (r.Confirmed, r.Pin, r.Remember);
            });

        Closed += (_, _) => { _discovery.Dispose(); _coordinator.Dispose(); };

        _discovery.SetIdentity(_settings.ClientId, Environment.MachineName);
        _discovery.SetHintIp(_settings.LastIp);
        _discovery.Start();
        AppendLog(LumaDesk.Localization.L10n.T("ready_log", DesktopAppUpdater.GetCurrentVersion()));
        _ = CheckUpdateAsync(silent: true);
    }

    private Control BuildLayout(string osName)
    {
        var root = new StackPanel { Margin = new Thickness(18), Spacing = 10 };

        // Header
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new TextBlock
        {
            Text = "LumaDesk",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White
        });
        header.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#161D2C")),
            BorderBrush = new SolidColorBrush(Color.Parse("#263044")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"v{DesktopAppUpdater.GetCurrentVersion()} • {osName}",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.Parse("#94A3B8"))
            }
        });
        root.Children.Add(header);
        root.Children.Add(_updateBanner);

        // Card Tablet
        var tabletCard = new StackPanel { Spacing = 6 };
        tabletCard.Children.Add(SectionLabel(LumaDesk.Localization.L10n.T("tablet_section").ToUpperInvariant()));
        tabletCard.Children.Add(_tabletTitle);
        tabletCard.Children.Add(_tabletSub);
        tabletCard.Children.Add(_tabletPicker);

        var ipRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        _ipBox.Watermark = LumaDesk.Localization.L10n.T("ip_placeholder");
        _ipBox.Text = _settings.LastIp;
        ipRow.Children.Add(_ipBox);
        var ipBtn = new Button { Content = LumaDesk.Localization.L10n.T("use_ip"), Padding = new Thickness(12, 6) };
        ipBtn.Click += (_, _) => ApplyManualIp();
        Grid.SetColumn(ipBtn, 2);
        ipRow.Children.Add(ipBtn);
        tabletCard.Children.Add(ipRow);
        root.Children.Add(Card(tabletCard));

        // Card Monitor e Qualidade
        var cfgCard = new StackPanel { Spacing = 8 };
        cfgCard.Children.Add(SectionLabel($"{LumaDesk.Localization.L10n.T("monitor_section")} & {LumaDesk.Localization.L10n.T("quality_section")}".ToUpperInvariant()));
        cfgCard.Children.Add(_monitorCombo);

        var qRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*,8,*") };
        qRow.Children.Add(_qualityCombo);
        Grid.SetColumn(_fpsCombo, 2);
        qRow.Children.Add(_fpsCombo);
        Grid.SetColumn(_codecCombo, 4);
        qRow.Children.Add(_codecCombo);
        cfgCard.Children.Add(qRow);
        _autoConnectCheck.Content = LumaDesk.Localization.L10n.T("auto_connect_paired");
        cfgCard.Children.Add(_autoConnectCheck);
        root.Children.Add(Card(cfgCard));

        // Botão principal
        _heroBtn.Background = new SolidColorBrush(Color.Parse("#22D3EE"));
        _heroBtn.Foreground = new SolidColorBrush(Color.Parse("#0B0F17"));
        _heroBtn.Click += (_, _) => OnHeroClick();
        root.Children.Add(_heroBtn);
        root.Children.Add(_telemetryText);

        // Ferramentas, idioma e log
        var tools = new WrapPanel { Orientation = Orientation.Horizontal };
        var forgetBtn = new Button { Content = LumaDesk.Localization.L10n.T("btn_forget_pins"), FontSize = 11.5, Padding = new Thickness(10, 5), Margin = new Thickness(0, 0, 8, 6) };
        forgetBtn.Click += (_, _) =>
        {
            _settings.TrustedTablets.Clear();
            _settings.Save();
            AppendLog(LumaDesk.Localization.L10n.T("pins_cleared"));
        };
        var updCheckBtn = new Button { Content = LumaDesk.Localization.L10n.T("btn_update_check"), FontSize = 11.5, Padding = new Thickness(10, 5), Margin = new Thickness(0, 0, 8, 6) };
        updCheckBtn.Click += async (_, _) => await CheckUpdateAsync(silent: false);
        _languageCombo.Margin = new Thickness(0, 0, 8, 6);
        tools.Children.Add(forgetBtn);
        tools.Children.Add(updCheckBtn);
        tools.Children.Add(_languageCombo);
        root.Children.Add(tools);
        root.Children.Add(_logBox);

        return root;
    }

    private void PopulateOptions()
    {
        foreach (var q in DesktopSettings.QualityPresets) _qualityCombo.Items.Add(q.Label);
        foreach (var fps in new[] { 30, 60, 90, 120 }) _fpsCombo.Items.Add($"{fps} FPS");
        _codecCombo.Items.Add("H.264");
        _codecCombo.Items.Add("HEVC");
        foreach (var lang in LumaDesk.Localization.L10n.Options) _languageCombo.Items.Add(lang);
        _languageCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents || _languageCombo.SelectedItem is not LumaDesk.Localization.LanguageOption opt) return;
            _settings.Language = opt.Code;
            _settings.Save();
            LumaDesk.Localization.L10n.SetLanguage(opt.Code);
            _autoConnectCheck.Content = LumaDesk.Localization.L10n.T("auto_connect_paired");
            UpdateTabletUi();
        };

        _qualityCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents || _qualityCombo.SelectedIndex < 0) return;
            _settings.QualityIndex = _qualityCombo.SelectedIndex;
            _coordinator.ApplyLiveSettings();
        };
        _fpsCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents || _fpsCombo.SelectedIndex < 0) return;
            int[] vals = [30, 60, 90, 120];
            _settings.Fps = vals[Math.Clamp(_fpsCombo.SelectedIndex, 0, 3)];
            _coordinator.ApplyLiveSettings();
        };
        _codecCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents || _codecCombo.SelectedIndex < 0) return;
            _settings.Codec = _codecCombo.SelectedIndex == 1 ? "hevc" : "h264";
            _coordinator.ApplyLiveSettings();
        };
        _autoConnectCheck.IsCheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.AutoConnect = _autoConnectCheck.IsChecked == true;
            _settings.Save();
        };
        _tabletPicker.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            if (_tabletPicker.SelectedItem is TabletEndpoint ep)
            {
                _selectedTablet = ep;
                _ipBox.Text = ep.Ip;
                UpdateTabletUi();
            }
        };
    }

    private void LoadMonitors()
    {
        _monitors = DesktopMonitorEnumerator.GetMonitors();
        _monitorCombo.Items.Clear();
        foreach (var m in _monitors) _monitorCombo.Items.Add(m);
        if (_monitors.Count > 0) _monitorCombo.SelectedIndex = 0;
    }

    private void SyncUi()
    {
        _suppressEvents = true;
        _qualityCombo.SelectedIndex = Math.Clamp(_settings.QualityIndex, 0, DesktopSettings.QualityPresets.Length - 1);
        _fpsCombo.SelectedIndex = Array.IndexOf([30, 60, 90, 120], _settings.Fps) is var i and >= 0 ? i : 1;
        _codecCombo.SelectedIndex = string.Equals(_settings.Codec, "hevc", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _languageCombo.SelectedIndex = LumaDesk.Localization.L10n.IndexOfOption(_settings.Language);
        _autoConnectCheck.IsChecked = _settings.AutoConnect;
        _suppressEvents = false;
    }

    private void OnDevicesUpdated(List<TabletEndpoint> devices)
    {
        _suppressEvents = true;
        _tabletPicker.Items.Clear();
        foreach (var d in devices) _tabletPicker.Items.Add(d);
        _tabletPicker.IsVisible = devices.Count > 1;

        var requested = devices.FirstOrDefault(d => d.ConnectRequestedByTablet);
        if (devices.Count > 0)
        {
            var preferred = requested
                ?? (_selectedTablet != null ? devices.FirstOrDefault(d => d.Ip == _selectedTablet.Ip) : null)
                ?? devices[0];
            _selectedTablet = preferred;
            _ipBox.Text = preferred.Ip;
            _discovery.SetHintIp(preferred.Ip);
            _tabletPicker.SelectedItem = preferred;
        }
        else if (_selectedTablet?.Transport != TabletTransportKind.Manual)
        {
            _selectedTablet = null;
        }
        _suppressEvents = false;

        UpdateTabletUi();

        if (requested != null && !_coordinator.IsActive)
        {
            _userManuallyDisconnected = false;
            StartSession();
            return;
        }

        bool trusted = _selectedTablet != null && !string.IsNullOrEmpty(_selectedTablet.TabletId) &&
                       _settings.TrustedTablets.ContainsKey(_selectedTablet.TabletId);
        if (_settings.AutoConnect && trusted && !_userManuallyDisconnected && !_coordinator.IsActive &&
            _selectedTablet != null && _selectedTablet.Transport != TabletTransportKind.Manual)
        {
            StartSession();
        }
    }

    private void ApplyManualIp()
    {
        if (!HostPortParser.TryParse(_ipBox.Text, LumaFrameProtocol.DefaultMediaPort, out var host, out var port))
        {
            AppendLog("Invalid IP.");
            return;
        }
        _selectedTablet = new TabletEndpoint("Tablet (Manual)", host, port, LumaFrameProtocol.DefaultControlPort, "—", true, TabletTransportKind.Manual);
        _discovery.SetHintIp(host);
        UpdateTabletUi();
        StartSession();
    }

    private void OnHeroClick()
    {
        if (_coordinator.IsActive)
        {
            _userManuallyDisconnected = true;
            _coordinator.StopSession();
            UpdateTabletUi();
            return;
        }
        if (_selectedTablet == null)
        {
            ApplyManualIp();
            return;
        }
        _userManuallyDisconnected = false;
        StartSession();
    }

    private void StartSession()
    {
        if (_selectedTablet == null) return;
        var mon = _monitorCombo.SelectedItem as DesktopMonitor ?? _monitors.FirstOrDefault();
        if (mon == null) return;
        _settings.LastIp = _selectedTablet.Ip;
        _settings.Save();
        _coordinator.StartSession(mon, _selectedTablet.Ip, _selectedTablet.MediaPort, _selectedTablet.TransportLabel);
    }

    private void UpdateTabletUi()
    {
        if (_selectedTablet != null)
        {
            _tabletTitle.Text = $"{_selectedTablet.DeviceName} ({_selectedTablet.TransportLabel})";
            _tabletSub.Text = $"{_selectedTablet.Ip}:{_selectedTablet.MediaPort}";
            if (!_coordinator.IsActive) _heroBtn.Content = LumaDesk.Localization.L10n.T("connect_now");
        }
        else
        {
            _tabletTitle.Text = LumaDesk.Localization.L10n.T("waiting_tablet");
            _tabletSub.Text = LumaDesk.Localization.L10n.T("waiting_tablet_sub");
            if (!_coordinator.IsActive) _heroBtn.Content = LumaDesk.Localization.L10n.T("connect");
        }
    }

    private void OnStateChanged(DesktopSessionSnapshot snap)
    {
        _heroBtn.Content = snap.IsActive
            ? LumaDesk.Localization.L10n.T("disconnect")
            : (_selectedTablet != null ? LumaDesk.Localization.L10n.T("connect_now") : LumaDesk.Localization.L10n.T("connect"));
        _telemetryText.Text = string.IsNullOrEmpty(snap.TelemetryText) ? snap.StatusText : snap.TelemetryText;
    }

    private async Task CheckUpdateAsync(bool silent)
    {
        if (silent) await Task.Delay(2000);
        var info = await DesktopAppUpdater.CheckForUpdateAsync();
        if (info != null)
        {
            _pendingUpdate = info;
            _updateText.Text = LumaDesk.Localization.L10n.T("update_available", info.LatestVersion, DesktopAppUpdater.GetCurrentVersion());
            _updateBtn.Content = LumaDesk.Localization.L10n.T("update_now");
            _updateBanner.IsVisible = true;
            AppendLog($"[Update] v{info.LatestVersion} available on GitHub!");
        }
        else if (!silent)
        {
            AppendLog(LumaDesk.Localization.L10n.T("up_to_date", DesktopAppUpdater.GetCurrentVersion()));
        }
    }

    private async Task ApplyUpdateAsync()
    {
        if (_pendingUpdate == null) return;
        _updateBtn.IsEnabled = false;
        _updateBtn.Content = LumaDesk.Localization.L10n.T("downloading");
        try
        {
            var ok = await DesktopAppUpdater.DownloadAndApplyAsync(_pendingUpdate,
                pct => Dispatcher.UIThread.Post(() => _updateBtn.Content = $"Baixando {pct}%"));
            if (ok) Close();
        }
        catch (Exception ex)
        {
            AppendLog($"[Update] Erro: {ex.Message}");
            _updateBtn.IsEnabled = true;
            _updateBtn.Content = "Tentar novamente";
        }
    }

    private void AppendLog(string line)
    {
        _logBox.Text = (_logBox.Text ?? "") + line + Environment.NewLine;
        _logBox.CaretIndex = _logBox.Text.Length;
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 10,
        FontWeight = FontWeight.SemiBold,
        Foreground = new SolidColorBrush(Color.Parse("#64748B"))
    };

    private static Border Card(Control child) => new()
    {
        Background = new SolidColorBrush(Color.Parse("#111723")),
        BorderBrush = new SolidColorBrush(Color.Parse("#1E293B")),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(14),
        Child = child
    };
}

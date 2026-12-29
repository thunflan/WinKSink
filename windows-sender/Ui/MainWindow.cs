using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using LumaDesk.Audio;
using LumaDesk.Config;
using LumaDesk.Display;
using LumaDesk.Localization;
using LumaDesk.Network;
using LumaDesk.Streaming;

namespace LumaDesk.Ui;

public sealed class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly AppSettings _settings;
    private readonly TabletDiscoveryService _discovery = new();
    private readonly StreamingCoordinator _coordinator;
    private readonly TrayController _tray;

    private List<MonitorTarget> _monitors = [];
    private List<AudioDeviceOption> _audioDevices = [];
    private TabletEndpoint? _selectedTablet;
    private bool _userManuallyDisconnected;
    private bool _allowExit;
    private bool _advancedExpanded;
    private bool _logExpanded;
    private bool _manualIpExpanded;
    private bool _suppressEvents;

    // UI refs
    private readonly Ellipse _statusDot = new() { Width = 9, Height = 9, Fill = ObsidianTheme.Warning };
    private readonly TextBlock _tabletTitle = new() { FontFamily = ObsidianTheme.UiFont, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = ObsidianTheme.TextPrimary };
    private readonly TextBlock _tabletSubtitle = new() { FontFamily = ObsidianTheme.MonoFont, FontSize = 11.5, Foreground = ObsidianTheme.TextSecondary };
    private readonly Border _transportBadge = new() { CornerRadius = new CornerRadius(999), Padding = new Thickness(9, 3, 9, 3), Visibility = Visibility.Collapsed };
    private readonly TextBlock _transportBadgeText = new() { FontFamily = ObsidianTheme.UiFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
    private readonly StackPanel _manualIpPanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ComboBox _tabletPickerCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly TextBox _ipBox = ObsidianTheme.CreateDarkTextBox("IP do tablet");
    private readonly ComboBox _monitorCombo = ObsidianTheme.CreateDarkComboBox();
    private readonly ComboBox _engineCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly Button[] _qualityButtons = new Button[4];
    private readonly Button _audioToggleBtn;
    private readonly CheckBox _autoConnectCheck;
    private readonly Button _heroBtn;
    private readonly TextBlock _telemetryText = new() { FontFamily = ObsidianTheme.MonoFont, FontSize = 11.5, Foreground = ObsidianTheme.TextSecondary, HorizontalAlignment = HorizontalAlignment.Center };

    // Painel avançado
    private readonly Border _advancedPanel;
    private readonly ComboBox _codecCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly ComboBox _fpsCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly ComboBox _latencyCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly ComboBox _captureCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly ComboBox _encoderCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly ComboBox _audioDeviceCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly ComboBox _transportCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly ComboBox _languageCombo = ObsidianTheme.CreateDarkComboBox(32);
    private readonly CheckBox _inputCheck;
    private readonly CheckBox _autoTouchKbCheck;
    private readonly CheckBox _trayCheck;
    private readonly CheckBox _startWithWindowsCheck;
    private readonly Border _logContainer;
    private readonly TextBox _logBox;
    private readonly Border _updateBanner;
    private readonly TextBlock _updateText;
    private readonly Button _updateBtn;
    private LumaDesk.Update.ReleaseUpdateInfo? _pendingUpdate;

    public MainWindow(bool startMinimized = false)
    {
        _settings = AppSettings.Load();
        LumaDesk.Localization.L10n.SetLanguage(_settings.Language);
        _settings.StartWithWindows = WindowsStartupHelper.IsEnabled();
        _coordinator = new StreamingCoordinator(_settings);
        _tray = new TrayController(
            onOpen: RestoreFromTray,
            onToggleAudio: () => Dispatcher.Invoke(() => { _coordinator.ToggleAudio(); SyncControlsFromSettings(); }),
            onDisconnect: () => Dispatcher.Invoke(DisconnectManually),
            onExit: () => Dispatcher.Invoke(ExitCompletely));

        Title = "LumaDesk";
        try
        {
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/lumadesk.ico"));
        }
        catch { }
        Width = 490;
        MaxHeight = Math.Max(520, SystemParameters.WorkArea.Height - 40);
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        Background = ObsidianTheme.BgCanvas;
        Foreground = ObsidianTheme.TextPrimary;
        FontFamily = ObsidianTheme.UiFont;
        SizeChanged += (_, _) => KeepWindowOnScreen();

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46,
            CornerRadius = new CornerRadius(14),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        _audioToggleBtn = ObsidianTheme.CreateRoundedButton(
            LumaDesk.Localization.L10n.T("audio_off"),
            ObsidianTheme.BgElevated,
            ObsidianTheme.TextSecondary,
            cornerRadius: 10,
            padding: new Thickness(12, 7, 12, 7),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 12);
        _audioToggleBtn.Click += (_, _) =>
        {
            _coordinator.ToggleAudio();
            SyncControlsFromSettings();
        };

        _autoConnectCheck = ObsidianTheme.CreateDarkCheckBox(LumaDesk.Localization.L10n.T("auto_connect"), _settings.AutoConnect);
        _autoConnectCheck.Checked += (_, _) => SavePref(() => _settings.AutoConnect = true);
        _autoConnectCheck.Unchecked += (_, _) => SavePref(() => _settings.AutoConnect = false);

        _heroBtn = ObsidianTheme.CreateRoundedButton(
            LumaDesk.Localization.L10n.T("waiting_tablet"),
            ObsidianTheme.AccentHeroGradient,
            ObsidianTheme.BgCanvas,
            cornerRadius: 12,
            padding: new Thickness(0, 12, 0, 12),
            fontSize: 14,
            weight: FontWeights.SemiBold);
        _heroBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
        _heroBtn.Click += (_, _) => OnHeroClicked();

        _inputCheck = ObsidianTheme.CreateDarkCheckBox(LumaDesk.Localization.L10n.T("input_check"), _settings.InputEnabled);
        _inputCheck.Checked += (_, _) => SavePref(() => _settings.InputEnabled = true);
        _inputCheck.Unchecked += (_, _) => SavePref(() => _settings.InputEnabled = false);

        _autoTouchKbCheck = ObsidianTheme.CreateDarkCheckBox(LumaDesk.Localization.L10n.T("touch_kb_check"), _settings.AutoTouchKeyboard);
        _autoTouchKbCheck.Checked += (_, _) =>
        {
            if (_suppressEvents) return;
            SavePref(() => _settings.AutoTouchKeyboard = true);
            _coordinator.NotifySettingsSync();
        };
        _autoTouchKbCheck.Unchecked += (_, _) =>
        {
            if (_suppressEvents) return;
            SavePref(() => _settings.AutoTouchKeyboard = false);
            _coordinator.NotifySettingsSync();
        };

        _trayCheck = ObsidianTheme.CreateDarkCheckBox(LumaDesk.Localization.L10n.T("tray_check"), _settings.MinimizeToTray);
        _trayCheck.Checked += (_, _) => SavePref(() => _settings.MinimizeToTray = true);
        _trayCheck.Unchecked += (_, _) => SavePref(() => _settings.MinimizeToTray = false);

        _startWithWindowsCheck = ObsidianTheme.CreateDarkCheckBox(LumaDesk.Localization.L10n.T("startup_check"), _settings.StartWithWindows);
        _startWithWindowsCheck.Checked += (_, _) =>
        {
            if (_suppressEvents) return;
            if (WindowsStartupHelper.SetEnabled(true))
            {
                SavePref(() => _settings.StartWithWindows = true);
                AppendLog("[LumaDesk] Inicialização automática com o Windows ativada (HKCU, Zero-ADM).");
            }
            else
            {
                _suppressEvents = true;
                _startWithWindowsCheck.IsChecked = false;
                _suppressEvents = false;
            }
        };
        _startWithWindowsCheck.Unchecked += (_, _) =>
        {
            if (_suppressEvents) return;
            WindowsStartupHelper.SetEnabled(false);
            SavePref(() => _settings.StartWithWindows = false);
            AppendLog("[LumaDesk] Inicialização automática com o Windows desativada.");
        };

        _logBox = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = ObsidianTheme.BgCanvas,
            Foreground = ObsidianTheme.TextSecondary,
            BorderThickness = new Thickness(0),
            FontFamily = ObsidianTheme.MonoFont,
            FontSize = 11,
            Height = 120
        };
        _logContainer = new Border
        {
            Background = ObsidianTheme.BgCanvas,
            BorderBrush = ObsidianTheme.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = _logBox
        };

        _updateText = new TextBlock
        {
            Text = "Atualização disponível",
            FontFamily = ObsidianTheme.UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ObsidianTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        _updateBtn = ObsidianTheme.CreateRoundedButton(
            "Atualizar",
            ObsidianTheme.AccentHeroGradient,
            ObsidianTheme.BgCanvas,
            cornerRadius: 8,
            padding: new Thickness(12, 5, 12, 5),
            fontSize: 11.5,
            weight: FontWeights.SemiBold);
        _updateBtn.Click += async (_, _) => await ApplyPendingUpdateAsync();

        var updateGrid = new Grid();
        updateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        updateGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        updateGrid.Children.Add(_updateText);
        Grid.SetColumn(_updateBtn, 1);
        updateGrid.Children.Add(_updateBtn);

        _updateBanner = new Border
        {
            Background = ObsidianTheme.AccentSoft,
            BorderBrush = ObsidianTheme.Accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
            Child = updateGrid
        };

        _tabletSubtitle.TextWrapping = TextWrapping.Wrap;
        _updateText.TextWrapping = TextWrapping.Wrap;
        _telemetryText.TextWrapping = TextWrapping.Wrap;

        _advancedPanel = BuildAdvancedPanel();

        var rootWrapper = new DockPanel { LastChildFill = true };
        var topLine = new Border
        {
            Height = 2,
            Background = ObsidianTheme.TopAccentLine,
            CornerRadius = new CornerRadius(14, 14, 0, 0)
        };
        DockPanel.SetDock(topLine, Dock.Top);
        rootWrapper.Children.Add(topLine);

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = BuildRootLayout()
        };
        rootWrapper.Children.Add(scroller);

        var outerBorder = new Border
        {
            Background = ObsidianTheme.BgCanvas,
            BorderBrush = ObsidianTheme.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Child = rootWrapper
        };
        Content = outerBorder;

        PopulateOptions();
        LoadMonitors();
        LoadAudioDevices();
        SyncControlsFromSettings();
        UpdateTabletCardUI();

        _discovery.DevicesUpdated += list => Dispatcher.Invoke(() => OnDevicesUpdated(list));
        _coordinator.StateChanged += snap => Dispatcher.Invoke(() => OnSessionStateChanged(snap));
        _coordinator.LogLine += line => Dispatcher.Invoke(() => AppendLog(line));
        _coordinator.RemoteSettingsChanged += () => Dispatcher.Invoke(SyncControlsFromSettings);
        _coordinator.PinProvider = (host, err) => Dispatcher.Invoke(() =>
        {
            if (!IsVisible) RestoreFromTray();
            var res = PinPromptDialog.ShowPrompt(this, _selectedTablet?.DeviceName ?? host, err);
            return (res.Confirmed, res.Pin, res.RememberDevice);
        });

        SourceInitialized += (_, _) => ApplyWindowChromeHints();
        Closing += OnWindowClosing;
        Closed += (_, _) => Cleanup();

        _discovery.SetIdentity(_settings.ClientId, Environment.MachineName);
        _discovery.SetHintIp(_settings.LastIp);
        _discovery.Start();
        AppendLog(L10n.T("ready_log", LumaDesk.Update.AppUpdater.GetCurrentVersion()));
        _ = CheckForUpdatesAsync(silent: true);
    }

    private UIElement BuildRootLayout()
    {
        var stack = new StackPanel { Margin = new Thickness(18, 12, 18, 18) };

        // 1. Barra de título minimalista
        var titleBar = new Grid { Height = 36, Margin = new Thickness(0, 0, 0, 12) };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brandRow.Children.Add(_statusDot);
        brandRow.Children.Add(new TextBlock
        {
            Text = "LumaDesk",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = ObsidianTheme.TextPrimary,
            Margin = new Thickness(9, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        brandRow.Children.Add(new Border
        {
            Background = ObsidianTheme.BgElevated,
            BorderBrush = ObsidianTheme.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"v{LumaDesk.Update.AppUpdater.GetCurrentVersion()} • Zero-Admin",
                FontSize = 10,
                FontWeight = FontWeights.Medium,
                Foreground = ObsidianTheme.TextMuted
            }
        });
        titleBar.Children.Add(brandRow);

        var winButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        WindowChrome.SetIsHitTestVisibleInChrome(winButtons, true);

        var logTopBtn = CreateCaptionButton("Log", L10n.T("tip_log"));
        logTopBtn.Click += (_, _) =>
        {
            _advancedExpanded = true;
            _advancedPanel.Visibility = Visibility.Visible;
            _logExpanded = !_logExpanded;
            _logContainer.Visibility = _logExpanded ? Visibility.Visible : Visibility.Collapsed;
        };
        var gearBtn = CreateCaptionButton("⚙", L10n.T("tip_settings"));
        gearBtn.Click += (_, _) =>
        {
            _advancedExpanded = !_advancedExpanded;
            _advancedPanel.Visibility = _advancedExpanded ? Visibility.Visible : Visibility.Collapsed;
        };
        var minBtn = CreateCaptionButton("—", L10n.T("tip_minimize"));
        minBtn.Click += (_, _) => WindowState = WindowState.Minimized;
        var closeBtn = CreateCaptionButton("✕", L10n.T("tip_close"));
        closeBtn.Click += (_, _) => Close();

        winButtons.Children.Add(logTopBtn);
        winButtons.Children.Add(gearBtn);
        winButtons.Children.Add(minBtn);
        winButtons.Children.Add(closeBtn);
        Grid.SetColumn(winButtons, 1);
        titleBar.Children.Add(winButtons);
        stack.Children.Add(titleBar);
        stack.Children.Add(_updateBanner);

        // 2. Card do Tablet (Auto-descoberta + IP manual recolhível)
        var tabletStack = new StackPanel();
        var tabletTop = new Grid();
        tabletTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabletTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tabletInfo = new StackPanel();
        tabletInfo.Children.Add(ObsidianTheme.CreateSectionLabel(L10n.T("tablet_section")));
        tabletInfo.Children.Add(_tabletTitle);
        tabletInfo.Children.Add(_tabletSubtitle);
        tabletTop.Children.Add(tabletInfo);

        var tabletActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _transportBadge.Child = _transportBadgeText;
        tabletActions.Children.Add(_transportBadge);

        var manualBtn = ObsidianTheme.CreateRoundedButton(
            "IP",
            ObsidianTheme.BgElevated,
            ObsidianTheme.TextSecondary,
            cornerRadius: 8,
            padding: new Thickness(9, 4, 9, 4),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 11);
        manualBtn.Margin = new Thickness(8, 0, 0, 0);
        manualBtn.ToolTip = L10n.T("ip_placeholder");
        manualBtn.Click += (_, _) =>
        {
            _manualIpExpanded = !_manualIpExpanded;
            _manualIpPanel.Visibility = _manualIpExpanded ? Visibility.Visible : Visibility.Collapsed;
        };
        tabletActions.Children.Add(manualBtn);
        Grid.SetColumn(tabletActions, 1);
        tabletTop.Children.Add(tabletActions);
        tabletStack.Children.Add(tabletTop);

        _tabletPickerCombo.Margin = new Thickness(0, 8, 0, 0);
        _tabletPickerCombo.Visibility = Visibility.Collapsed;
        _tabletPickerCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            if (_tabletPickerCombo.SelectedItem is TabletEndpoint chosen)
            {
                _selectedTablet = chosen;
                _ipBox.Text = chosen.Ip;
                _discovery.SetHintIp(chosen.Ip);
                UpdateTabletCardUI();
            }
        };
        tabletStack.Children.Add(_tabletPickerCombo);

        _ipBox.Width = 240;
        _ipBox.Text = _settings.LastIp;
        _ipBox.Margin = new Thickness(0, 0, 8, 0);
        _ipBox.TextChanged += (_, _) =>
        {
            if (!_coordinator.IsActive && _selectedTablet == null)
            {
                UpdateTabletCardUI();
            }
        };
        _ipBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ApplyManualIpAndConnect();
                e.Handled = true;
            }
        };
        var applyIpBtn = ObsidianTheme.CreateRoundedButton(
            L10n.T("connect"),
            ObsidianTheme.AccentSoft,
            ObsidianTheme.Accent,
            cornerRadius: 8,
            padding: new Thickness(14, 6, 14, 6),
            fontSize: 12);
        applyIpBtn.Click += (_, _) => ApplyManualIpAndConnect();
        _manualIpPanel.Children.Add(_ipBox);
        _manualIpPanel.Children.Add(applyIpBtn);
        _manualIpExpanded = true;
        _manualIpPanel.Visibility = Visibility.Visible;
        tabletStack.Children.Add(_manualIpPanel);

        stack.Children.Add(WrapMargin(ObsidianTheme.CreateCard(tabletStack), 0, 0, 0, 10));

        // 3. Card do Monitor
        var monStack = new StackPanel();
        monStack.Children.Add(ObsidianTheme.CreateSectionLabel(L10n.T("monitor_section")));
        var monRow = new Grid();
        monRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        monRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _monitorCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            if (_monitorCombo.SelectedItem is MonitorTarget m && _coordinator.IsConnected)
                _coordinator.UpdateMonitor(m);
        };
        monRow.Children.Add(_monitorCombo);

        var refreshBtn = ObsidianTheme.CreateRoundedButton(
            "↻",
            ObsidianTheme.BgElevated,
            ObsidianTheme.TextSecondary,
            cornerRadius: 9,
            padding: new Thickness(11, 0, 11, 0),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 15);
        refreshBtn.Height = 34;
        refreshBtn.Margin = new Thickness(8, 0, 0, 0);
        refreshBtn.Click += (_, _) => { LoadMonitors(); LoadAudioDevices(); };
        Grid.SetColumn(refreshBtn, 1);
        monRow.Children.Add(refreshBtn);
        monStack.Children.Add(monRow);

        stack.Children.Add(WrapMargin(ObsidianTheme.CreateCard(monStack), 0, 0, 0, 10));

        // 4. Barra rápida: Qualidade + Áudio + Auto-conectar
        var quickCardStack = new StackPanel();
        var qualHeader = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        qualHeader.Children.Add(ObsidianTheme.CreateSectionLabel(L10n.T("quality_section")));
        quickCardStack.Children.Add(qualHeader);

        var qualGrid = new UniformGridCompat();
        string[] qualKeys = ["q_low", "q_med", "q_high", "q_ultra"];
        for (int i = 0; i < AppSettings.QualityPresets.Length; i++)
        {
            int idx = i;
            var btn = ObsidianTheme.CreateRoundedButton(
                L10n.T(qualKeys[i]),
                ObsidianTheme.BgElevated,
                ObsidianTheme.TextSecondary,
                cornerRadius: 9,
                padding: new Thickness(0, 7, 0, 7),
                border: ObsidianTheme.BorderSubtle,
                fontSize: 12);
            btn.Margin = new Thickness(i == 0 ? 0 : 4, 0, i == 3 ? 0 : 4, 0);
            btn.Click += (_, _) =>
            {
                _settings.QualityIndex = idx;
                _settings.Save();
                SyncControlsFromSettings();
                _coordinator.ApplyLiveSettings();
            };
            _qualityButtons[i] = btn;
            qualGrid.Add(btn);
        }
        quickCardStack.Children.Add(qualGrid.Element);

        var subQuickRow = new Grid { Margin = new Thickness(0, 11, 0, 0) };
        subQuickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        subQuickRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        subQuickRow.Children.Add(_audioToggleBtn);
        _autoConnectCheck.HorizontalAlignment = HorizontalAlignment.Right;
        _autoConnectCheck.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_autoConnectCheck, 1);
        subQuickRow.Children.Add(_autoConnectCheck);
        quickCardStack.Children.Add(subQuickRow);

        var engineLabel = ObsidianTheme.CreateSectionLabel(L10n.T("engine_section"));
        engineLabel.Margin = new Thickness(0, 11, 0, 4);
        quickCardStack.Children.Add(engineLabel);
        quickCardStack.Children.Add(_engineCombo);

        stack.Children.Add(WrapMargin(ObsidianTheme.CreateCard(quickCardStack, new Thickness(16, 12, 16, 12)), 0, 0, 0, 12));

        // 5. Botão principal + Telemetria
        stack.Children.Add(_heroBtn);
        _telemetryText.Margin = new Thickness(0, 9, 0, 0);
        stack.Children.Add(_telemetryText);

        // 6. Painel expansível de Ajustes Avançados
        stack.Children.Add(_advancedPanel);

        return stack;
    }

    private Border BuildAdvancedPanel()
    {
        var panel = new StackPanel();
        panel.Children.Add(ObsidianTheme.CreateSectionLabel(L10n.T("tip_settings")));

        var grid = new Grid { Margin = new Thickness(0, 2, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 4; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddLabeled(grid, 0, 0, L10n.T("codec_label"), _codecCombo);
        AddLabeled(grid, 0, 2, L10n.T("fps_label"), _fpsCombo);
        AddLabeled(grid, 1, 0, L10n.T("latency_label"), _latencyCombo);
        AddLabeled(grid, 1, 2, L10n.T("capture_label"), _captureCombo);
        AddLabeled(grid, 2, 0, L10n.T("encoder_label"), _encoderCombo);
        AddLabeled(grid, 2, 2, L10n.T("audio_device_label"), _audioDeviceCombo);
        AddLabeled(grid, 3, 0, L10n.T("transport_label"), _transportCombo);
        AddLabeled(grid, 3, 2, L10n.T("language_label"), _languageCombo);
        panel.Children.Add(grid);

        _inputCheck.Margin = new Thickness(0, 2, 0, 6);
        _autoTouchKbCheck.Margin = new Thickness(0, 0, 0, 6);
        _trayCheck.Margin = new Thickness(0, 0, 0, 6);
        _startWithWindowsCheck.Margin = new Thickness(0, 0, 0, 10);
        panel.Children.Add(_inputCheck);
        panel.Children.Add(_autoTouchKbCheck);
        panel.Children.Add(_trayCheck);
        panel.Children.Add(_startWithWindowsCheck);

        var toolsRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        var adbBtn = ObsidianTheme.CreateRoundedButton(
            L10n.T("btn_adb"),
            ObsidianTheme.BgElevated,
            ObsidianTheme.TextSecondary,
            cornerRadius: 8,
            padding: new Thickness(11, 6, 11, 6),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 11.5);
        adbBtn.Margin = new Thickness(0, 0, 8, 6);
        adbBtn.Click += (_, _) =>
        {
            int ctrlPort = _settings.Port == LumaDesk.Protocol.LumaFrameProtocol.DefaultMediaPort
                ? LumaDesk.Protocol.LumaFrameProtocol.DefaultControlPort
                : _settings.Port + 10;
            if (_discovery.TrySetupAdbForward(_settings.Port, ctrlPort, out var detail))
            {
                AppendLog($"[ADB] {detail}");
                SetManualEndpoint("127.0.0.1", _settings.Port, TabletTransportKind.UsbAdb, "Tablet (USB ADB)");
            }
            else
            {
                AppendLog($"[ADB] {detail}");
            }
        };

        var diagBtn = ObsidianTheme.CreateRoundedButton(
            L10n.T("btn_diag"),
            ObsidianTheme.BgElevated,
            ObsidianTheme.TextSecondary,
            cornerRadius: 8,
            padding: new Thickness(11, 6, 11, 6),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 11.5);
        diagBtn.Margin = new Thickness(0, 0, 8, 6);
        diagBtn.Click += (_, _) =>
        {
            _logExpanded = !_logExpanded;
            _logContainer.Visibility = _logExpanded ? Visibility.Visible : Visibility.Collapsed;
        };

        var copyLogBtn = ObsidianTheme.CreateRoundedButton(
            L10n.T("btn_copy_log"),
            ObsidianTheme.BgElevated,
            ObsidianTheme.Accent,
            cornerRadius: 8,
            padding: new Thickness(11, 6, 11, 6),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 11.5);
        copyLogBtn.Margin = new Thickness(0, 0, 8, 6);
        copyLogBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_logBox.Text);
                AppendLog("[LumaDesk] Log copied to clipboard.");
            }
            catch { }
        };

        var forgetPinsBtn = ObsidianTheme.CreateRoundedButton(
            L10n.T("btn_forget_pins"),
            ObsidianTheme.BgElevated,
            ObsidianTheme.Danger,
            cornerRadius: 8,
            padding: new Thickness(11, 6, 11, 6),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 11.5);
        forgetPinsBtn.Margin = new Thickness(0, 0, 8, 6);
        forgetPinsBtn.Click += (_, _) =>
        {
            _settings.TrustedTablets.Clear();
            _settings.Save();
            AppendLog(L10n.T("pins_cleared"));
        };

        var checkUpdateBtn = ObsidianTheme.CreateRoundedButton(
            L10n.T("btn_update_check"),
            ObsidianTheme.BgElevated,
            ObsidianTheme.TextSecondary,
            cornerRadius: 8,
            padding: new Thickness(11, 6, 11, 6),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 11.5);
        checkUpdateBtn.Margin = new Thickness(0, 0, 8, 6);
        checkUpdateBtn.Click += async (_, _) => await CheckForUpdatesAsync(silent: false);

        toolsRow.Children.Add(adbBtn);
        toolsRow.Children.Add(diagBtn);
        toolsRow.Children.Add(copyLogBtn);
        toolsRow.Children.Add(forgetPinsBtn);
        toolsRow.Children.Add(checkUpdateBtn);
        panel.Children.Add(toolsRow);
        panel.Children.Add(_logContainer);

        return new Border
        {
            Background = ObsidianTheme.BgSurface,
            BorderBrush = ObsidianTheme.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = panel
        };
    }

    private void PopulateOptions()
    {
        _codecCombo.Items.Add("H.264 (Universal)");
        _codecCombo.Items.Add("HEVC (H.265 — Nítido)");
        _codecCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.Codec = _codecCombo.SelectedIndex == 1 ? "hevc" : "h264";
            _settings.Save();
            _coordinator.ApplyLiveSettings();
        };

        foreach (var fps in new[] { 30, 60, 90, 120 }) _fpsCombo.Items.Add($"{fps} FPS");
        _fpsCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            var values = new[] { 30, 60, 90, 120 };
            _settings.Fps = values[Math.Clamp(_fpsCombo.SelectedIndex, 0, 3)];
            _settings.Save();
            _coordinator.ApplyLiveSettings();
        };

        _latencyCombo.Items.Add("Zero (Direto)");
        _latencyCombo.Items.Add("Equilibrado (Pacing)");
        _latencyCombo.Items.Add("Estável");
        _latencyCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.LatencyMode = Math.Clamp(_latencyCombo.SelectedIndex, 0, 2);
            _settings.Save();
            _coordinator.ApplyLiveSettings();
        };

        _captureCombo.Items.Add("Auto (DXGI → GDI)");
        _captureCombo.Items.Add("DXGI (ddagrab)");
        _captureCombo.Items.Add("GDI (gdigrab)");
        _captureCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.CaptureMode = Math.Clamp(_captureCombo.SelectedIndex, 0, 2);
            _settings.Save();
            _coordinator.ApplyLiveSettings();
        };

        _encoderCombo.Items.Add("Auto (GPU → CPU)");
        _encoderCombo.Items.Add("NVENC (NVIDIA)");
        _encoderCombo.Items.Add("QSV (Intel)");
        _encoderCombo.Items.Add("AMF (AMD)");
        _encoderCombo.Items.Add("CPU (x264/x265)");
        _encoderCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.EncoderChoice = Math.Clamp(_encoderCombo.SelectedIndex, 0, 4);
            _settings.Save();
            _coordinator.ApplyLiveSettings();
        };

        _audioDeviceCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            if (_audioDeviceCombo.SelectedItem is AudioDeviceOption opt)
            {
                _settings.AudioDeviceId = opt.Id;
                _settings.Save();
                _coordinator.ApplyLiveSettings();
            }
        };

        _transportCombo.Items.Add("Auto (USB→TCP / Wi-Fi→UDP+FEC)");
        _transportCombo.Items.Add("UDP + FEC (Moonlight)");
        _transportCombo.Items.Add("TCP (spacedesk)");
        _transportCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.TransportMode = Math.Clamp(_transportCombo.SelectedIndex, 0, 2);
            _settings.Save();
            _coordinator.ApplyLiveSettings();
        };

        _engineCombo.Items.Add("Native DXGI + GPU HW (Sunshine-style — Recommended)");
        _engineCombo.Items.Add("FFmpeg (Compatibility)");
        _engineCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.EngineMode = Math.Clamp(_engineCombo.SelectedIndex, 0, 1);
            _settings.Save();
            _coordinator.ApplyLiveSettings();
        };

        foreach (var opt in L10n.Options) _languageCombo.Items.Add(opt);
        _languageCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressEvents || _languageCombo.SelectedItem is not LanguageOption opt) return;
            _settings.Language = opt.Code;
            _settings.Save();
            L10n.SetLanguage(opt.Code);
            ApplyLanguageToControls();
        };
    }

    private void ApplyLanguageToControls()
    {
        string[] qualKeys = ["q_low", "q_med", "q_high", "q_ultra"];
        for (int i = 0; i < _qualityButtons.Length && i < qualKeys.Length; i++)
        {
            _qualityButtons[i].Content = L10n.T(qualKeys[i]);
        }
        _audioToggleBtn.Content = _settings.AudioEnabled ? L10n.T("audio_on") : L10n.T("audio_off");
        _autoConnectCheck.Content = L10n.T("auto_connect");
        _inputCheck.Content = L10n.T("input_check");
        _autoTouchKbCheck.Content = L10n.T("touch_kb_check");
        _trayCheck.Content = L10n.T("tray_check");
        _startWithWindowsCheck.Content = L10n.T("startup_check");
        _updateBtn.Content = L10n.T("update_now");
        if (_coordinator.IsActive)
        {
            _heroBtn.Content = L10n.T("disconnect");
        }
        else
        {
            UpdateTabletCardUI();
        }
    }

    private void LoadMonitors()
    {
        _suppressEvents = true;
        _monitors = MonitorEnumerator.GetMonitors();
        _monitorCombo.Items.Clear();
        int preferred = 0;
        for (int i = 0; i < _monitors.Count; i++)
        {
            _monitorCombo.Items.Add(_monitors[i]);
            if (!_monitors[i].IsPrimary && preferred == 0) preferred = i;
        }
        if (_monitorCombo.Items.Count > 0) _monitorCombo.SelectedIndex = preferred;
        _suppressEvents = false;
    }

    private void LoadAudioDevices()
    {
        _suppressEvents = true;
        _audioDevices = WasapiAudioStreamer.ListRenderDevices();
        _audioDeviceCombo.Items.Clear();
        int selected = 0;
        for (int i = 0; i < _audioDevices.Count; i++)
        {
            _audioDeviceCombo.Items.Add(_audioDevices[i]);
            if (_audioDevices[i].Id == _settings.AudioDeviceId) selected = i;
        }
        if (_audioDeviceCombo.Items.Count > 0) _audioDeviceCombo.SelectedIndex = selected;
        _suppressEvents = false;
    }

    private void SyncControlsFromSettings()
    {
        _suppressEvents = true;
        for (int i = 0; i < _qualityButtons.Length; i++)
        {
            bool active = i == _settings.QualityIndex;
            _qualityButtons[i].Background = active ? ObsidianTheme.AccentSoft : ObsidianTheme.BgElevated;
            _qualityButtons[i].Foreground = active ? ObsidianTheme.Accent : ObsidianTheme.TextSecondary;
            _qualityButtons[i].BorderBrush = active ? ObsidianTheme.Accent : ObsidianTheme.BorderSubtle;
        }

        _audioToggleBtn.Content = _settings.AudioEnabled ? L10n.T("audio_on") : L10n.T("audio_off");
        _audioToggleBtn.Background = _settings.AudioEnabled ? ObsidianTheme.AccentSoft : ObsidianTheme.BgElevated;
        _audioToggleBtn.Foreground = _settings.AudioEnabled ? ObsidianTheme.Accent : ObsidianTheme.TextSecondary;
        _audioToggleBtn.BorderBrush = _settings.AudioEnabled ? ObsidianTheme.Accent : ObsidianTheme.BorderSubtle;

        _autoConnectCheck.IsChecked = _settings.AutoConnect;
        _inputCheck.IsChecked = _settings.InputEnabled;
        _autoTouchKbCheck.IsChecked = _settings.AutoTouchKeyboard;
        _trayCheck.IsChecked = _settings.MinimizeToTray;
        _startWithWindowsCheck.IsChecked = _settings.StartWithWindows;
        _codecCombo.SelectedIndex = string.Equals(_settings.Codec, "hevc", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _fpsCombo.SelectedIndex = Array.IndexOf([30, 60, 90, 120], _settings.Fps) is var fi and >= 0 ? fi : 1;
        _latencyCombo.SelectedIndex = Math.Clamp(_settings.LatencyMode, 0, 2);
        _captureCombo.SelectedIndex = Math.Clamp(_settings.CaptureMode, 0, 2);
        _encoderCombo.SelectedIndex = Math.Clamp(_settings.EncoderChoice, 0, 4);
        _transportCombo.SelectedIndex = Math.Clamp(_settings.TransportMode, 0, 2);
        _engineCombo.SelectedIndex = Math.Clamp(_settings.EngineMode, 0, 1);
        _languageCombo.SelectedIndex = L10n.IndexOfOption(_settings.Language);
        _suppressEvents = false;
    }

    private void OnDevicesUpdated(List<TabletEndpoint> devices)
    {
        _suppressEvents = true;
        _tabletPickerCombo.Items.Clear();
        foreach (var d in devices) _tabletPickerCombo.Items.Add(d);
        _tabletPickerCombo.Visibility = devices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        TabletEndpoint? requestedByTablet = devices.FirstOrDefault(d => d.ConnectRequestedByTablet);

        if (devices.Count > 0)
        {
            var preferred = requestedByTablet
                ?? (_selectedTablet != null ? devices.FirstOrDefault(d => d.Ip == _selectedTablet.Ip) : null)
                ?? devices[0];

            if (_selectedTablet == null || requestedByTablet != null ||
                _selectedTablet.Transport != TabletTransportKind.Manual ||
                preferred.Transport is TabletTransportKind.UsbTethering or TabletTransportKind.UsbAdb)
            {
                _selectedTablet = preferred;
                _ipBox.Text = preferred.Ip;
                _discovery.SetHintIp(preferred.Ip);
                _manualIpExpanded = false;
                _manualIpPanel.Visibility = Visibility.Collapsed;
            }
            _tabletPickerCombo.SelectedItem = _selectedTablet;
        }
        else if (_selectedTablet?.Transport != TabletTransportKind.Manual)
        {
            _selectedTablet = null;
            if (!_manualIpExpanded && !_coordinator.IsActive)
            {
                _manualIpExpanded = true;
                _manualIpPanel.Visibility = Visibility.Visible;
            }
        }
        _suppressEvents = false;

        UpdateTabletCardUI();

        // 1. Se o usuário clicou em "Conectar" direto no tablet, inicia a conexão imediatamente!
        if (requestedByTablet != null && !_coordinator.IsActive)
        {
            _userManuallyDisconnected = false;
            AppendLog($"[LumaDesk] Connection request from {requestedByTablet.DeviceName} ({requestedByTablet.Ip}).");
            StartSelectedSession();
            return;
        }

        // 2. Segurança: Auto-conectar só dispara automaticamente para tablets já pareados (TrustedTablets)
        bool isTrusted = _selectedTablet != null &&
            !string.IsNullOrEmpty(_selectedTablet.TabletId) &&
            _settings.TrustedTablets.ContainsKey(_selectedTablet.TabletId);

        if (_settings.AutoConnect && isTrusted && !_userManuallyDisconnected && !_coordinator.IsActive &&
            _selectedTablet != null && _selectedTablet.Transport != TabletTransportKind.Manual)
        {
            StartSelectedSession();
        }
    }

    private void UpdateTabletCardUI()
    {
        if (_selectedTablet != null)
        {
            _tabletTitle.Text = _selectedTablet.DeviceName;
            _tabletSubtitle.Text = $"{_selectedTablet.Ip}:{_selectedTablet.MediaPort}" +
                (_selectedTablet.ScreenSize != "—" ? $" • {_selectedTablet.ScreenSize}" : "");
            _transportBadge.Visibility = Visibility.Visible;
            bool isUsb = _selectedTablet.Transport is TabletTransportKind.UsbTethering or TabletTransportKind.UsbAdb;
            _transportBadge.Background = isUsb ? ObsidianTheme.AccentSoft : ObsidianTheme.BgElevated;
            _transportBadgeText.Foreground = isUsb ? ObsidianTheme.Accent : ObsidianTheme.TextSecondary;
            _transportBadgeText.Text = _selectedTablet.TransportLabel;

            if (!_coordinator.IsActive)
            {
                _heroBtn.Content = L10n.T("connect_now");
                _heroBtn.IsEnabled = true;
                _heroBtn.Background = ObsidianTheme.AccentHeroGradient;
                _heroBtn.Foreground = ObsidianTheme.BgCanvas;
            }
        }
        else
        {
            _tabletTitle.Text = L10n.T("waiting_tablet");
            _tabletSubtitle.Text = L10n.T("waiting_tablet_sub");
            _transportBadge.Visibility = Visibility.Collapsed;

            if (!_coordinator.IsActive)
            {
                var typed = _ipBox.Text.Trim();
                bool hasTyped = LumaDesk.Protocol.HostPortParser.TryParse(typed, _settings.Port, out var parsedHost, out _);
                _heroBtn.Content = hasTyped ? L10n.T("connect_to", parsedHost) : L10n.T("searching_tablet");
                _heroBtn.IsEnabled = hasTyped;
                _heroBtn.Background = hasTyped ? ObsidianTheme.AccentHeroGradient : ObsidianTheme.BgElevated;
                _heroBtn.Foreground = hasTyped ? ObsidianTheme.BgCanvas : ObsidianTheme.TextSecondary;
            }
        }
    }

    private void ApplyManualIpAndConnect()
    {
        var raw = _ipBox.Text.Trim();
        if (!LumaDesk.Protocol.HostPortParser.TryParse(raw, LumaDesk.Protocol.LumaFrameProtocol.DefaultMediaPort, out var host, out var port))
        {
            _telemetryText.Text = L10n.T("ip_placeholder");
            _telemetryText.Foreground = ObsidianTheme.Warning;
            return;
        }
        _settings.Port = port;
        _discovery.SetHintIp(host);
        SetManualEndpoint(host, port, TabletTransportKind.Manual, "Tablet (Manual IP)");
        StartSelectedSession();
    }

    private void SetManualEndpoint(string ip, int mediaPort, TabletTransportKind kind, string name)
    {
        int ctrlPort = mediaPort == LumaDesk.Protocol.LumaFrameProtocol.DefaultMediaPort
            ? LumaDesk.Protocol.LumaFrameProtocol.DefaultControlPort
            : mediaPort + 10;
        _selectedTablet = new TabletEndpoint(name, ip, mediaPort, ctrlPort, "—", true, kind);
        _settings.LastIp = ip;
        _settings.Port = mediaPort;
        _settings.Save();
        _userManuallyDisconnected = false;
        UpdateTabletCardUI();
    }

    private void OnHeroClicked()
    {
        if (_coordinator.IsActive)
        {
            DisconnectManually();
            return;
        }

        _userManuallyDisconnected = false;
        if (_selectedTablet == null || _manualIpPanel.Visibility == Visibility.Visible)
        {
            var raw = _ipBox.Text.Trim();
            if (LumaDesk.Protocol.HostPortParser.TryParse(raw, LumaDesk.Protocol.LumaFrameProtocol.DefaultMediaPort, out var host, out var port))
            {
                _discovery.SetHintIp(host);
                SetManualEndpoint(host, port, TabletTransportKind.Manual, "Tablet (Manual IP)");
            }
        }
        StartSelectedSession();
    }

    private void StartSelectedSession()
    {
        if (_selectedTablet == null) return;
        if (_monitorCombo.SelectedItem is not MonitorTarget monitor)
        {
            LoadMonitors();
            monitor = _monitors.FirstOrDefault()!;
            if (monitor == null) return;
        }

        _settings.LastIp = _selectedTablet.Ip;
        _settings.Port = _selectedTablet.MediaPort;
        _settings.Save();
        _coordinator.StartSession(monitor, _selectedTablet.Ip, _selectedTablet.MediaPort, _selectedTablet.TransportLabel);
    }

    private void DisconnectManually()
    {
        _userManuallyDisconnected = true;
        _coordinator.StopSession();
        UpdateTabletCardUI();
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        try
        {
            if (silent) await Task.Delay(2000);
            else AppendLog("[Update] Checking GitHub releases...");

            var info = await LumaDesk.Update.AppUpdater.CheckForUpdateAsync();
            if (info != null)
            {
                _pendingUpdate = info;
                _updateText.Text = L10n.T("update_available", info.LatestVersion, info.CurrentVersion);
                _updateBtn.Content = L10n.T("update_now");
                _updateBtn.IsEnabled = true;
                _updateBanner.Visibility = Visibility.Visible;
                AppendLog($"[Update] v{info.LatestVersion} available on GitHub!");
            }
            else if (!silent)
            {
                AppendLog(L10n.T("up_to_date", LumaDesk.Update.AppUpdater.GetCurrentVersion()));
            }
        }
        catch (Exception ex)
        {
            if (!silent) AppendLog($"[Update] Check failed: {ex.Message}");
        }
    }

    private async Task ApplyPendingUpdateAsync()
    {
        var update = _pendingUpdate;
        if (update == null) return;

        _updateBtn.IsEnabled = false;
        _updateBtn.Content = L10n.T("downloading");
        try
        {
            var started = await LumaDesk.Update.AppUpdater.DownloadAndApplyUpdateAsync(
                update,
                pct => Dispatcher.Invoke(() => _updateBtn.Content = L10n.T("downloading_pct", pct)));
            if (started)
            {
                AppendLog($"[Update] Updating to v{update.LatestVersion}...");
                ExitCompletely();
            }
            else
            {
                _updateBtn.IsEnabled = true;
                _updateBtn.Content = L10n.T("retry");
                AppendLog("[Update] Could not prepare executable replacement.");
            }
        }
        catch (Exception ex)
        {
            _updateBtn.IsEnabled = true;
            _updateBtn.Content = L10n.T("retry");
            AppendLog($"[Update] Download error: {ex.Message}");
        }
    }

    private void OnSessionStateChanged(SessionSnapshot snap)
    {
        _statusDot.Fill = snap.IsConnected
            ? ObsidianTheme.Success
            : (snap.IsActive ? ObsidianTheme.Warning : ObsidianTheme.TextMuted);

        if (snap.IsActive)
        {
            _heroBtn.Content = L10n.T("disconnect");
            _heroBtn.IsEnabled = true;
            _heroBtn.Background = ObsidianTheme.DangerSoft;
            _heroBtn.Foreground = ObsidianTheme.Danger;
        }
        else
        {
            UpdateTabletCardUI();
        }

        _telemetryText.Text = string.IsNullOrEmpty(snap.TelemetryText) ? snap.StatusText : snap.TelemetryText;
        _telemetryText.Foreground = snap.IsConnected
            ? ObsidianTheme.Success
            : (snap.IsActive ? ObsidianTheme.Warning : ObsidianTheme.TextSecondary);
        _tray.UpdateState(snap.StatusText, snap.IsConnected, snap.AudioEnabled);

        if (snap.IsConnected && _settings.MinimizeToTray && IsVisible)
        {
            Hide();
            _tray.ShowBalloon("LumaDesk", snap.TelemetryText);
        }
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitCompletely()
    {
        _allowExit = true;
        Close();
        System.Windows.Application.Current.Shutdown();
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowExit && (_settings.MinimizeToTray || _coordinator.IsActive))
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void Cleanup()
    {
        _discovery.Dispose();
        _coordinator.Dispose();
        _tray.Dispose();
    }

    private void AppendLog(string line)
    {
        _logBox.AppendText(line + Environment.NewLine);
        if (_logBox.Text.Length > 12000)
        {
            _logBox.Text = _logBox.Text[^8000..];
        }
        _logBox.ScrollToEnd();
    }

    private void SavePref(Action mutate)
    {
        mutate();
        _settings.Save();
    }

    private void ApplyWindowChromeHints()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int round = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        }
        catch { }
    }

    private void KeepWindowOnScreen()
    {
        try
        {
            var wa = SystemParameters.WorkArea;
            MaxHeight = Math.Max(520, wa.Height - 40);
            if (ActualHeight <= 0) return;
            if (Top + ActualHeight > wa.Bottom - 8)
            {
                Top = Math.Max(wa.Top + 12, wa.Bottom - ActualHeight - 12);
            }
            if (Left + ActualWidth > wa.Right - 8)
            {
                Left = Math.Max(wa.Left + 12, wa.Right - ActualWidth - 12);
            }
        }
        catch { }
    }

    private static Button CreateCaptionButton(string glyph, string tip)
    {
        var btn = ObsidianTheme.CreateRoundedButton(
            glyph,
            Brushes.Transparent,
            ObsidianTheme.TextSecondary,
            cornerRadius: 7,
            padding: new Thickness(9, 4, 9, 4),
            fontSize: 12);
        btn.ToolTip = tip;
        return btn;
    }

    private static void AddLabeled(Grid grid, int row, int col, string label, UIElement ctrl)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        sp.Children.Add(ObsidianTheme.CreateSectionLabel(label));
        sp.Children.Add(ctrl);
        Grid.SetRow(sp, row);
        Grid.SetColumn(sp, col);
        grid.Children.Add(sp);
    }

    private static FrameworkElement WrapMargin(FrameworkElement el, double l, double t, double r, double b)
    {
        el.Margin = new Thickness(l, t, r, b);
        return el;
    }

    private sealed class UniformGridCompat
    {
        public System.Windows.Controls.Primitives.UniformGrid Element { get; } = new() { Rows = 1, Columns = 4 };
        public void Add(UIElement el) => Element.Children.Add(el);
    }
}

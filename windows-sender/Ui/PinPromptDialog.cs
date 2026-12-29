using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LumaDesk.Ui;

public sealed record PinPromptResult(bool Confirmed, string Pin, bool RememberDevice);

/// <summary>
/// Diálogo minimalista Dark Obsidian para entrada do PIN de pareamento de 6 dígitos
/// exibido no tablet Android na primeira conexão.
/// </summary>
public sealed class PinPromptDialog : Window
{
    private readonly TextBox _pinBox;
    private readonly CheckBox _rememberCheck;
    private bool _confirmed;

    private PinPromptDialog(string deviceName, string? errorMessage)
    {
        Title = "Pareamento LumaDesk";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        Background = ObsidianTheme.BgCanvas;
        Foreground = ObsidianTheme.TextPrimary;
        FontFamily = ObsidianTheme.UiFont;

        var root = new StackPanel();
        root.Children.Add(new Border
        {
            Height = 2,
            Background = ObsidianTheme.TopAccentLine,
            CornerRadius = new CornerRadius(14, 14, 0, 0)
        });

        var body = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        body.Children.Add(new TextBlock
        {
            Text = LumaDesk.Localization.L10n.T("pin_title"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = ObsidianTheme.TextPrimary
        });
        body.Children.Add(new TextBlock
        {
            Text = LumaDesk.Localization.L10n.T("pin_prompt", deviceName),
            FontSize = 12.5,
            Foreground = ObsidianTheme.TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 12)
        });

        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            body.Children.Add(new TextBlock
            {
                Text = errorMessage,
                FontSize = 12,
                Foreground = ObsidianTheme.Danger,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }

        _pinBox = ObsidianTheme.CreateDarkTextBox("000000");
        _pinBox.FontFamily = ObsidianTheme.MonoFont;
        _pinBox.FontSize = 20;
        _pinBox.FontWeight = FontWeights.Bold;
        _pinBox.HorizontalContentAlignment = HorizontalAlignment.Center;
        _pinBox.MaxLength = 7; // permite espaço no meio
        _pinBox.Height = 44;
        _pinBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Confirm();
            else if (e.Key == Key.Escape) Close();
        };
        body.Children.Add(_pinBox);

        _rememberCheck = ObsidianTheme.CreateDarkCheckBox(LumaDesk.Localization.L10n.T("pin_remember"), true);
        _rememberCheck.Margin = new Thickness(0, 12, 0, 16);
        body.Children.Add(_rememberCheck);

        var btnRow = new Grid();
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cancelBtn = ObsidianTheme.CreateRoundedButton(
            LumaDesk.Localization.L10n.T("cancel"),
            ObsidianTheme.BgElevated,
            ObsidianTheme.TextSecondary,
            cornerRadius: 10,
            padding: new Thickness(0, 9, 0, 9),
            border: ObsidianTheme.BorderSubtle,
            fontSize: 12.5);
        cancelBtn.Click += (_, _) => Close();
        Grid.SetColumn(cancelBtn, 0);
        btnRow.Children.Add(cancelBtn);

        var okBtn = ObsidianTheme.CreateRoundedButton(
            LumaDesk.Localization.L10n.T("connect"),
            ObsidianTheme.AccentHeroGradient,
            ObsidianTheme.BgCanvas,
            cornerRadius: 10,
            padding: new Thickness(0, 9, 0, 9),
            fontSize: 12.5,
            weight: FontWeights.SemiBold);
        okBtn.Click += (_, _) => Confirm();
        Grid.SetColumn(okBtn, 2);
        btnRow.Children.Add(okBtn);

        body.Children.Add(btnRow);
        root.Children.Add(body);

        Content = new Border
        {
            Background = ObsidianTheme.BgSurface,
            BorderBrush = ObsidianTheme.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Child = root
        };

        Loaded += (_, _) =>
        {
            _pinBox.Focus();
            _pinBox.SelectAll();
        };
    }

    private void Confirm()
    {
        var digits = new string(_pinBox.Text.Where(char.IsDigit).ToArray());
        if (digits.Length < 4) return;
        _confirmed = true;
        Close();
    }

    public static PinPromptResult ShowPrompt(Window? owner, string deviceName, string? errorMessage = null)
    {
        var dlg = new PinPromptDialog(deviceName, errorMessage);
        if (owner != null && owner.IsVisible)
        {
            dlg.Owner = owner;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.Topmost = true;
        }
        dlg.ShowDialog();
        var digits = new string(dlg._pinBox.Text.Where(char.IsDigit).ToArray());
        return new PinPromptResult(dlg._confirmed, digits, dlg._rememberCheck.IsChecked == true);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LumaDesk.Desktop.Ui;

public sealed record DesktopPinResult(bool Confirmed, string Pin, bool Remember);

public sealed class PinDialog : Window
{
    private readonly TextBox _pinBox;
    private readonly CheckBox _rememberCheck;
    private bool _confirmed;

    public PinDialog(string deviceName, string? error)
    {
        Title = "Pareamento LumaDesk";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#0B0F17"));

        var stack = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        stack.Children.Add(new TextBlock
        {
            Text = LumaDesk.Localization.L10n.T("pin_title"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White
        });
        stack.Children.Add(new TextBlock
        {
            Text = LumaDesk.Localization.L10n.T("pin_prompt", deviceName),
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.Parse("#94A3B8")),
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(error))
        {
            stack.Children.Add(new TextBlock
            {
                Text = error,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#F87171")),
                TextWrapping = TextWrapping.Wrap
            });
        }

        _pinBox = new TextBox
        {
            Watermark = "000000",
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MaxLength = 7
        };
        stack.Children.Add(_pinBox);

        _rememberCheck = new CheckBox
        {
            Content = LumaDesk.Localization.L10n.T("pin_remember"),
            IsChecked = true,
            Foreground = new SolidColorBrush(Color.Parse("#CBD5E1"))
        };
        stack.Children.Add(_rememberCheck);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancelBtn = new Button { Content = LumaDesk.Localization.L10n.T("cancel"), Padding = new Thickness(14, 7) };
        cancelBtn.Click += (_, _) => Close();
        var okBtn = new Button
        {
            Content = LumaDesk.Localization.L10n.T("connect"),
            Padding = new Thickness(16, 7),
            Background = new SolidColorBrush(Color.Parse("#22D3EE")),
            Foreground = new SolidColorBrush(Color.Parse("#0B0F17")),
            FontWeight = FontWeight.SemiBold
        };
        okBtn.Click += (_, _) =>
        {
            var digits = new string((_pinBox.Text ?? "").Where(char.IsDigit).ToArray());
            if (digits.Length >= 4) { _confirmed = true; Close(); }
        };
        row.Children.Add(cancelBtn);
        row.Children.Add(okBtn);
        stack.Children.Add(row);

        Content = stack;
    }

    public DesktopPinResult BuildResult()
    {
        var digits = new string((_pinBox.Text ?? "").Where(char.IsDigit).ToArray());
        return new DesktopPinResult(_confirmed, digits, _rememberCheck.IsChecked == true);
    }
}

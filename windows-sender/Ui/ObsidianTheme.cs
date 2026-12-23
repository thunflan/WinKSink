using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LumaDesk.Ui;

public static class ObsidianTheme
{
    public static readonly Color BgCanvasColor = Color.FromRgb(0x0B, 0x0D, 0x11);
    public static readonly Color BgSurfaceColor = Color.FromRgb(0x13, 0x17, 0x20);
    public static readonly Color BgElevatedColor = Color.FromRgb(0x19, 0x1F, 0x2B);
    public static readonly Color BorderSubtleColor = Color.FromRgb(0x1F, 0x26, 0x33);
    public static readonly Color TextPrimaryColor = Color.FromRgb(0xF3, 0xF6, 0xFA);
    public static readonly Color TextSecondaryColor = Color.FromRgb(0x8B, 0x95, 0xA5);
    public static readonly Color TextMutedColor = Color.FromRgb(0x56, 0x60, 0x70);
    public static readonly Color AccentColor = Color.FromRgb(0x38, 0xBD, 0xF8);
    public static readonly Color AccentHeroColor = Color.FromRgb(0x0E, 0xA5, 0xE9);
    public static readonly Color AccentHeroHoverColor = Color.FromRgb(0x38, 0xBD, 0xF8);
    public static readonly Color SuccessColor = Color.FromRgb(0x34, 0xD3, 0x99);
    public static readonly Color WarningColor = Color.FromRgb(0xFB, 0xBF, 0x24);
    public static readonly Color DangerColor = Color.FromRgb(0xEF, 0x44, 0x44);

    public static readonly SolidColorBrush BgCanvas = Freeze(new(BgCanvasColor));
    public static readonly SolidColorBrush BgSurface = Freeze(new(BgSurfaceColor));
    public static readonly SolidColorBrush BgElevated = Freeze(new(BgElevatedColor));
    public static readonly SolidColorBrush BorderSubtle = Freeze(new(BorderSubtleColor));
    public static readonly SolidColorBrush TextPrimary = Freeze(new(TextPrimaryColor));
    public static readonly SolidColorBrush TextSecondary = Freeze(new(TextSecondaryColor));
    public static readonly SolidColorBrush TextMuted = Freeze(new(TextMutedColor));
    public static readonly SolidColorBrush Accent = Freeze(new(AccentColor));
    public static readonly SolidColorBrush AccentSoft = Freeze(new(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8)));
    public static readonly SolidColorBrush AccentHero = Freeze(new(AccentHeroColor));
    public static readonly SolidColorBrush AccentHeroHover = Freeze(new(AccentHeroHoverColor));
    public static readonly LinearGradientBrush AccentHeroGradient = FreezeGradient(
        Color.FromRgb(0x38, 0xBD, 0xF8),
        Color.FromRgb(0x02, 0x84, 0xC7));
    public static readonly LinearGradientBrush TopAccentLine = FreezeGradient(
        Color.FromArgb(0x00, 0x38, 0xBD, 0xF8),
        Color.FromArgb(0x90, 0x38, 0xBD, 0xF8),
        Color.FromArgb(0x00, 0x0E, 0xA5, 0xE9));
    public static readonly SolidColorBrush Success = Freeze(new(SuccessColor));
    public static readonly SolidColorBrush SuccessSoft = Freeze(new(Color.FromArgb(0x26, 0x34, 0xD3, 0x99)));
    public static readonly SolidColorBrush Warning = Freeze(new(WarningColor));
    public static readonly SolidColorBrush Danger = Freeze(new(DangerColor));
    public static readonly SolidColorBrush DangerSoft = Freeze(new(Color.FromArgb(0x28, 0xEF, 0x44, 0x44)));

    public static readonly FontFamily UiFont = new("Segoe UI Variable, Segoe UI, sans-serif");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, monospace");

    private static SolidColorBrush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush FreezeGradient(params Color[] colors)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        double step = colors.Length > 1 ? 1.0 / (colors.Length - 1) : 1.0;
        for (int i = 0; i < colors.Length; i++)
            g.GradientStops.Add(new GradientStop(colors[i], i * step));
        g.Freeze();
        return g;
    }

    public static Border CreateCard(UIElement child, Thickness? padding = null) => new()
    {
        Background = BgSurface,
        BorderBrush = BorderSubtle,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14),
        Padding = padding ?? new Thickness(16, 14, 16, 14),
        Child = child
    };

    public static Button CreateRoundedButton(
        string text,
        Brush bg,
        Brush fg,
        double cornerRadius = 10,
        Thickness? padding = null,
        Brush? border = null,
        double fontSize = 13,
        FontWeight? weight = null)
    {
        var btn = new Button
        {
            Content = text,
            Background = bg,
            Foreground = fg,
            BorderBrush = border ?? Brushes.Transparent,
            BorderThickness = border != null ? new Thickness(1) : new Thickness(0),
            Padding = padding ?? new Thickness(12, 7, 12, 7),
            FontFamily = UiFont,
            FontSize = fontSize,
            FontWeight = weight ?? FontWeights.Medium,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "bd";
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(cornerRadius));
        borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

        var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        contentFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        contentFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(contentFactory);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };

        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.90, "bd"));
        template.Triggers.Add(hoverTrigger);

        var pressTrigger = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        pressTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.78, "bd"));
        template.Triggers.Add(pressTrigger);

        var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "bd"));
        template.Triggers.Add(disabledTrigger);

        btn.Template = template;
        return btn;
    }

    public static TextBlock CreateSectionLabel(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        Foreground = TextMuted,
        FontFamily = UiFont,
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 0, 0, 5)
    };

    public static ComboBox CreateDarkComboBox(double height = 34)
    {
        var cb = new ComboBox
        {
            Height = height,
            Foreground = TextPrimary,
            Background = BgElevated,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1),
            FontFamily = UiFont,
            FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, BgElevated));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, TextPrimary));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 7, 10, 7)));
        itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        var hlTrigger = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
        hlTrigger.Setters.Add(new Setter(Control.BackgroundProperty, AccentSoft));
        hlTrigger.Setters.Add(new Setter(Control.ForegroundProperty, Accent));
        itemStyle.Triggers.Add(hlTrigger);
        cb.ItemContainerStyle = itemStyle;

        // Template limpo sem bordas cinzas antigas do Windows
        var rootFactory = new FrameworkElementFactory(typeof(Grid));

        var toggleFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.ToggleButton));
        toggleFactory.Name = "ToggleButton";
        toggleFactory.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding("IsDropDownOpen")
            {
                Mode = System.Windows.Data.BindingMode.TwoWay,
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
        toggleFactory.SetValue(Control.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        toggleFactory.SetValue(Control.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        toggleFactory.SetValue(Control.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        toggleFactory.SetValue(Control.FocusableProperty, false);

        var tbBd = new FrameworkElementFactory(typeof(Border));
        tbBd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        tbBd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        tbBd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        tbBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        var arrow = new FrameworkElementFactory(typeof(TextBlock));
        arrow.SetValue(TextBlock.TextProperty, "▾");
        arrow.SetValue(TextBlock.ForegroundProperty, TextSecondary);
        arrow.SetValue(TextBlock.FontSizeProperty, 12.0);
        arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        tbBd.AppendChild(arrow);
        toggleFactory.SetValue(Control.TemplateProperty, new ControlTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton)) { VisualTree = tbBd });
        rootFactory.AppendChild(toggleFactory);

        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.Name = "ContentSite";
        cp.SetValue(UIElement.IsHitTestVisibleProperty, false);
        cp.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding("SelectionBoxItem")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        cp.SetBinding(ContentPresenter.ContentTemplateProperty, new System.Windows.Data.Binding("SelectionBoxItemTemplate")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        cp.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 28, 0));
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        rootFactory.AppendChild(cp);

        var popup = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.Popup));
        popup.Name = "Popup";
        popup.SetValue(System.Windows.Controls.Primitives.Popup.PlacementProperty, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        popup.SetBinding(System.Windows.Controls.Primitives.Popup.IsOpenProperty, new System.Windows.Data.Binding("IsDropDownOpen")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        popup.SetValue(System.Windows.Controls.Primitives.Popup.AllowsTransparencyProperty, true);
        popup.SetValue(UIElement.FocusableProperty, false);

        var popBorder = new FrameworkElementFactory(typeof(Border));
        popBorder.SetValue(Border.BackgroundProperty, BgElevated);
        popBorder.SetValue(Border.BorderBrushProperty, BorderSubtle);
        popBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        popBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        popBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0));
        popBorder.SetBinding(FrameworkElement.MinWidthProperty, new System.Windows.Data.Binding("ActualWidth")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });

        var sv = new FrameworkElementFactory(typeof(ScrollViewer));
        sv.SetValue(ScrollViewer.MaxHeightProperty, 220.0);
        sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        var itemsHost = new FrameworkElementFactory(typeof(StackPanel));
        itemsHost.SetValue(Panel.IsItemsHostProperty, true);
        sv.AppendChild(itemsHost);
        popBorder.AppendChild(sv);
        popup.AppendChild(popBorder);
        rootFactory.AppendChild(popup);

        cb.Template = new ControlTemplate(typeof(ComboBox)) { VisualTree = rootFactory };
        return cb;
    }

    public static TextBox CreateDarkTextBox(string placeholder = "")
    {
        return new TextBox
        {
            Background = BgElevated,
            Foreground = TextPrimary,
            CaretBrush = Accent,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            FontFamily = MonoFont,
            FontSize = 12.5,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = string.IsNullOrEmpty(placeholder) ? null : placeholder
        };
    }

    public static CheckBox CreateDarkCheckBox(string text, bool isChecked) => new()
    {
        Content = text,
        IsChecked = isChecked,
        Foreground = TextSecondary,
        FontFamily = UiFont,
        FontSize = 12.5,
        VerticalContentAlignment = VerticalAlignment.Center,
        Cursor = System.Windows.Input.Cursors.Hand
    };
}

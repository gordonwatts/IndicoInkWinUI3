using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace IndicoInk;

public sealed partial class MainWindow
{
    internal static T Named<T>(T element, string name) where T : FrameworkElement
    {
        AutomationProperties.SetName(element, name);
        ToolTipService.SetToolTip(element, name);
        return element;
    }

    internal static Style UiStyle(string key) => (Style)Application.Current.Resources[key];

    internal static Border Surface(UIElement child, double padding) => new()
    {
        Style = UiStyle("ContentCard"), Padding = new Thickness(padding), Child = child,
    };

    // Default buttons are translucent. Keep PDF colors out of their background
    // in every interaction state, just like the full-screen drawing palette.
    internal static Border FullscreenAction(Button button) => new()
    {
        Style = UiStyle("ReaderToolsSurface"),
        Child = button,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
    };

    internal static TextBlock Caption(string text) => new()
    {
        Text = text, Style = UiStyle("SecondaryCaption"), TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    internal static Button IconButton(Symbol symbol, string name, Action action)
    {
        var button = Named(Btn(name, action), name);
        button.Content = new SymbolIcon(symbol);
        button.Padding = new Thickness(7, 4, 7, 4);
        return button;
    }

    internal static MenuFlyoutItem Command(string label, Action click)
    {
        var item = new MenuFlyoutItem { Text = label };
        item.Click += (_, _) => click();
        return item;
    }

    internal static Button More(string name, params MenuFlyoutItemBase[] commands)
    {
        var menu = new MenuFlyout();
        foreach (var item in commands)
            menu.Items.Add(item);
        return Named(new Button { Content = new SymbolIcon(Symbol.More), Flyout = menu }, name);
    }

    internal static Windows.UI.Color InkColor(string hex)
    {
        var c = System.Drawing.ColorTranslator.FromHtml(hex);
        return Windows.UI.Color.FromArgb(255, c.R, c.G, c.B);
    }

    internal static Border Swatch(string hex) => new()
    {
        Width = 24, Height = 18, CornerRadius = new CornerRadius(3),
        BorderThickness = new Thickness(1),
        BorderBrush = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        Background = new SolidColorBrush(InkColor(hex)),
    };

    internal static string ColorName(string hex) =>
        hex.ToLowerInvariant() switch
        {
            "#111111" => "Black", "#d13438" => "Red", "#ca5010" => "Orange",
            "#107c10" => "Green", "#0078d4" => "Blue", "#ffffff" => "White",
            _ => "Custom color " + hex
        };
}

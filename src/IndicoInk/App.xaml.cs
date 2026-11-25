using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public partial class App : Application
{
    private Window? window;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new Window { Title = "IndicoInk", Content = new TextBlock { Text = "Conference library", Margin = new Thickness(24) } };
        window.Activate();
    }
}

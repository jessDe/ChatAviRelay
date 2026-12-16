using Microsoft.UI.Xaml;

namespace ChatAvi;

public partial class App : Application
{
    private RelayWindow? window;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new RelayWindow();
        window.Activate();
        _ = window.CheckForUpdatesAsync();
    }
}

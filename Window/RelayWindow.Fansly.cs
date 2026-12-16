using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private Window? _fanslyWindow;
    private static readonly Uri FanslyHome = new("https://fansly.com/");

    private void BindFanslyControls()
    {
        FanslyAppOptions.Visibility = VisibleIf(FanslyMode.SelectedIndex == 0);
        FanslyTabOptions.Visibility = VisibleIf(FanslyMode.SelectedIndex == 1);
        FanslyLogin.Click += (_, _) => OpenFanslyAccount();
        FanslyOpen.Click += (_, _) => OpenFansly(FanslyHome);
        FanslyExtension.Click += (_, _) =>
        {
            try
            {
                FanslyTabSource.ExportExtension(_paths.FanslyExtension);
                Process.Start(new ProcessStartInfo(_paths.FanslyExtension) { UseShellExecute = true });
                FanslyNotice("Select the FanslyBrowser folder in Load unpacked.");
            }
            catch (Exception ex) { FanslyNotice("Could not prepare the extension. " + ex.Message); }
        };
        FanslyMode.SelectionChanged += (_, _) =>
        {
            bool browser = FanslyMode.SelectedIndex == 1;
            FanslyAppOptions.Visibility = VisibleIf(!browser);
            FanslyTabOptions.Visibility = VisibleIf(browser);
            FanslyFeedback.Visibility = Visibility.Collapsed;
            if (browser) _fanslyWindow?.Close();
            RefreshFanslyRooms();
            SaveSettings();
        };
    }

    private void FanslyNotice(string message)
    {
        FanslyFeedback.Text = message;
        FanslyFeedback.Visibility = Visibility.Visible;
    }

    private void OpenFansly(Uri page)
    {
        if (!ChatProviders.Fansly.Owns(page)) return;
        try
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true });
            FanslyNotice(FanslyMode.SelectedIndex == 1
                ? "Open the extension on the live stream to share chat."
                : "To use this browser session, choose Signed-in browser tab.");
        }
        catch (Exception ex) { FanslyNotice("Could not open Fansly. " + ex.Message); }
    }

    private void AddFanslyPairing(SourceRow row)
    {
        var button = new Button { Content = "Copy room code", Visibility = Visibility.Collapsed };
        row.CopyCode = button;
        AutomationProperties.SetName(button, "Copy room code for " + row.Target.Address);
        button.Click += (_, _) =>
        {
            if (row.PairingCode is not string code) return;
            try
            {
                var data = new DataPackage();
                data.SetText(code);
                Clipboard.SetContent(data);
                FanslyNotice($"Code copied for {row.Target.Address}. Paste it into the ChatAvi extension on that room’s tab.");
            }
            catch (Exception ex) { FanslyNotice("Could not copy the room code. " + ex.Message); }
        };
        row.Container.Children.Add(button);
        SetFanslyView(row);
    }

    private static void ShowPairing(SourceRow row, string? code)
    {
        row.PairingCode = code;
        row.CopyCode!.Visibility = VisibleIf(code != null);
    }

    private void SetFanslyView(SourceRow row)
    {
        bool browser = FanslyMode.SelectedIndex == 1;
        row.Host.Visibility = Visibility.Collapsed;
        row.View.IsChecked = false;
        row.View.Content = browser ? "Open" : "View";
        AutomationProperties.SetName(row.View, (browser ? "Open in browser " : "Show viewer for ") + row.Target.Label);
    }

    private void RefreshFanslyRooms()
    {
        foreach (var row in _viewerRooms.Values.Where(row => row.ManualFansly).ToArray())
        {
            SetFanslyView(row);
            if (!_readingPages || !_modules.IsEnabled(ChatProviders.Fansly)) continue;
            row.Lifetime?.Cancel();
            StartViewer(row);
        }
        ArrangeLiveColumns(LiveColumns.ActualWidth);
    }

    // The account window shares only the manual Fansly profile. It never runs
    // a chat reader, so login pages and inbox content cannot enter the feed.
    private async void OpenFanslyAccount()
    {
        if (_fanslyWindow != null) { _fanslyWindow.Activate(); return; }
        var window = new Window { Title = "Fansly sign-in · ChatAvi" };
        _fanslyWindow = window;
        var root = new Grid();
        var header = new TitleBar { Title = window.Title };
        root.Children.Add(header);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Padding = new Thickness(14, 8, 14, 8), ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var notice = new TextBlock { Text = "Opening Fansly…", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var done = new Button { Content = "Done" };
        Grid.SetColumn(done, 1);
        bar.Children.Add(notice);
        bar.Children.Add(done);
        Grid.SetRow(bar, 1);
        var host = new Grid();
        Grid.SetRow(host, 2);
        root.Children.Add(bar);
        root.Children.Add(host);
        window.Content = root;
        ConfigureWindow(window, root, header);
        using var lifetime = new CancellationTokenSource();
        bool refresh = false;
        done.Click += (_, _) => { refresh = true; window.Close(); };
        window.Closed += (_, _) =>
        {
            _fanslyWindow = null;
            lifetime.Cancel();
            if (refresh && !_closing && FanslyMode.SelectedIndex == 0) RefreshFanslyRooms();
        };
        window.Activate();
        try
        {
            var browser = new ViewerBrowser(host, _paths.ChatPages(ChatProviders.Fansly), double.NaN, TimeSpan.Zero);
            await browser.OpenAsync(core =>
            {
                core.NavigationStarting += (_, args) =>
                {
                    if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var url) || url.Scheme != "https")
                    {
                        args.Cancel = true;
                        return;
                    }
                    notice.Text = $"https://{url.IdnHost}  ·  Click Done after signing in.";
                };
                core.NavigationCompleted += (_, args) =>
                {
                    if (!args.IsSuccess) notice.Text = "Could not load the page. Try Signed-in browser tab instead.";
                };
                core.Navigate(FanslyHome.AbsoluteUri);
                return Task.Delay(Timeout.Infinite, lifetime.Token);
            }, lifetime.Token);
        }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            FanslyNotice("Could not open Fansly sign-in. " + ex.GetBaseException().Message);
            window.Close();
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private ChatModules _modules = new();
    private ToggleSwitch _twitchToggle = null!;

    private IEnumerable<SourceRow> EnabledViewers =>
        _viewerRooms.Values.Where(row => _modules.IsEnabled(row.Target.Provider));

    private bool CanConnectTwitch => _modules.CanConnectTwitch(_channels.Count, _lobby != null);

    private void InitializeModules()
    {
        var template = (DataTemplate)Root.Resources["ModuleRow"];
        foreach (var provider in ChatProviders.All)
        {
            var row = (Grid)template.LoadContent();
            ((Viewbox)row.FindName("ModuleIcon")).Child = PlatformIcon(provider);
            ((TextBlock)row.FindName("ModuleName")).Text = provider.Name;
            var toggle = (ToggleSwitch)row.FindName("ModuleToggle");
            AutomationProperties.SetAutomationId(toggle, provider.Name + "Module");
            AutomationProperties.SetName(toggle, provider.Name);
            toggle.IsOn = _modules.IsEnabled(provider);
            if (provider == ChatProviders.Twitch) _twitchToggle = toggle;
            toggle.Toggled += (_, _) => SetModule(provider, toggle.IsOn);
            ModuleRows.Children.Add(row);
        }
        UpdateModuleNavigation();
    }

    private void UpdateModuleNavigation()
    {
        foreach (var (provider, page) in _platformPages)
            page.Visibility = VisibleIf(_modules.IsEnabled(provider));
        TestAlertSettings.Visibility = VisibleIf(_modules.Twitch);
    }

    private void SetModule(ChatProvider provider, bool enabled)
    {
        if (_closing || !_modules.SetEnabled(provider, enabled)) return;
        UpdateModuleNavigation();
        if (provider == ChatProviders.Fansly && !enabled) _fanslyWindow?.Close();
        if (provider == ChatProviders.Twitch)
        {
            if (!enabled)
            {
                DisconnectTwitch();
                ResetLiveFollows();
            }
            else if (LiveChatRunning && CanConnectTwitch)
            {
                _ = ConnectTwitchAsync();
            }
        }
        else
        {
            // Viewer rooms keep their draft and mounted host while disabled.
            // StartViewer waits for the previous WebView to finish closing.
            foreach (var row in _viewerRooms.Values.Where(r => r.Target.Provider == provider).ToArray())
            {
                if (!enabled && row.Automatic) RemoveViewer(row, manual: false);
                else if (!enabled) StopViewer(row, clearChat: _readingPages);
                else if (LiveChatRunning) StartViewer(row);
            }
            CheckRemainingViewers();
        }
        if (_modules.Names.Length == 0) StopLobby();
        if (enabled && !LiveChatRunning) TryAutoConnect();
        UpdateChannelControls();
        SaveSettings();
    }
}

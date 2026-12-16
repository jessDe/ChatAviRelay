using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Security.Cryptography;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private readonly VrcxBridge _bridge = new();
    private LobbyDiscovery? _lobby;
    private CancellationTokenSource? _chatCycle;
    private bool _waitingForLobby => _waitingClient != null;
    private TwitchChat? _waitingClient;
    private CancellationTokenSource? _discoverySession;
    private string? _lastLabelToken;
    private bool _legacyBridge;
    private long _lobbyResumeAt;

    private void ChangeLobby(bool loading)
    {
        if (_lobby == null) return;
        _lobbyResumeAt = loading ? Environment.TickCount64 + 90_000 : 0;
        var paused = _lobby.WorldChanged(loading);
        if (paused.Length == 0) return;
        if (_channels.Count > 0 && _lobby.Paused(_channels[0]))
        {
            SetPoll(null);
            SetTrain(null);
        }
        foreach (var key in paused)
            Moderate(ChatRemoval.ClearChannel(key, DateTimeOffset.MaxValue), send: false);
        _themePending = true;
        ScheduleNext();
    }

    private void RestoreLobby(LobbyOptions lobby)
    {
        LobbyEnabled.IsOn = lobby.Enabled;
        LobbyJoin.IsChecked = lobby.Join;
        LobbyPages.IsChecked = lobby.CheckPages;
        LobbyNotes.IsChecked = lobby.CheckNotes;
        SidebarLive.IsChecked = lobby.Sidebar;
        LobbyLeave.IsChecked = lobby.Leave;
        LobbyOffline.IsChecked = lobby.Offline;
        LobbyLimit.Value = Math.Clamp(lobby.Limit, 1, 75);
        LobbySeconds.Value = Math.Clamp(lobby.Seconds, 15, 3600);
    }

    private LobbyOptions CurrentLobbyOptions() => new(LobbyEnabled.IsOn, LobbyJoin.IsChecked == true,
        LobbyLeave.IsChecked == true, LobbyOffline.IsChecked == true,
        double.IsFinite(LobbyLimit.Value) ? (int)Math.Clamp(Math.Round(LobbyLimit.Value), 1, 75) : 10,
        double.IsFinite(LobbySeconds.Value) ? (int)Math.Clamp(Math.Round(LobbySeconds.Value), 15, 3600) : 60,
        LobbyPages.IsChecked == true, LobbyNotes.IsChecked == true, SidebarLive.IsChecked == true);

    private void InitializeLobby()
    {
        ShowLobbySetup();
        LobbyEnabled.Toggled += (_, _) => ApplyDiscovery();
        foreach (var toggle in new[] { LobbyJoin, LobbyPages, LobbyNotes, SidebarLive, LobbyLeave, LobbyOffline })
            toggle.Click += (_, _) => ApplyLobbyOptions();
        foreach (var number in new[] { LobbyLimit, LobbySeconds })
            number.ValueChanged += (_, _) => ApplyLobbyOptions();
        BridgeButton.Click += (_, _) =>
        {
            try
            {
                bool install = !_bridge.Installed || _bridge.NeedsUpdate;
                _bridge.SetInstalled(install);
                if (LobbyEnabled.IsOn == install) ApplyDiscovery();
                else LobbyEnabled.IsOn = install;
                _status.Text = install ? "Bridge installed. Restart VRCX to load it." : "Bridge removed. Restart VRCX.";
            }
            catch (Exception ex) { _status.Text = "Could not update VRCX custom.js. " + ex.Message; }
        };
    }

    private void ApplyLobbyOptions()
    {
        var options = CurrentLobbyOptions();
        _lobby?.ApplyOptions(options);
        if (!options.Sidebar) ClearSidebarLabels();
        SaveSettings();
    }

    private void ApplyDiscovery()
    {
        ShowLobbySetup();
        if (LobbyEnabled.IsOn)
        {
            if (LiveChatRunning) StartConnections(automatic: true);
            else TryAutoConnect();
        }
        else if (_lobby != null)
        {
            bool hadAutomaticRooms = _lobby.Automatic.Any(LobbyChannel.IsTwitch);
            StopLobby();
            if (_channels.Count == 0) DisconnectTwitch();
            else if (hadAutomaticRooms || _editingRooms != null) RestartTwitchRooms();
        }
        UpdateChannelControls();
        SaveSettings();
    }

    private void ShowLobbySetup()
    {
        LobbyStatus.Visibility = VisibleIf(LobbyEnabled.IsOn);
        try
        {
            bool installed = _bridge.Installed;
            bool update = installed && _bridge.NeedsUpdate;
            BridgeButton.Content = update ? "Update VRCX bridge" : installed ? "Remove VRCX bridge" : "Install VRCX bridge";
            LobbyStatus.Text = update ? "Update the bridge for live platform icons, then restart VRCX."
                : installed ? "Connect from a platform tab to start discovery."
                : "Install the VRCX bridge to start discovery.";
        }
        catch (Exception ex) { LobbyStatus.Text = ex.Message; }
    }

    private bool EnsureBridge()
    {
        try
        {
            if (_bridge.Installed)
            {
                _legacyBridge = _bridge.TwitchOnly;
                if (!_legacyBridge || _modules.Names is ["Twitch"]) return true;
                _status.Text = "Select Update VRCX bridge in VRCX, then restart VRCX.";
                return false;
            }
            _status.Text = "Open the VRCX tab and install the bridge first.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        return false;
    }

    private async Task WaitForLobbyChannel(Action<Uri, string> authorize, CancellationToken stop)
    {
        var client = TwitchClient();
        await client.SignInForDiscovery(authorize, stop);
        stop.ThrowIfCancellationRequested();
        HideSignIn();
        ShowAccount(client.AccountLogin);
        _waitingClient = client;
        UpdateChannelControls();
        _status.Text = "Waiting for a channel. Discovery is active.";
        FollowStatus.Text = "Choose a channel or wait for a live streamer.";
        _ = LoadLiveFollows();
        try
        {
            while (_channels.Count == 0) await Task.Delay(250, stop);
        }
        finally
        {
            _waitingClient = null;
            if (!_closing) ResetLiveFollows();
        }
    }

    // Discovery owns its polling lifetime. A Twitch reconnect or a lobby
    // without any Twitch channels must not stop other platforms.
    private void StartLobby()
    {
        if (_lobby != null) return;
        _demo = false;
        _test.Content = "Play sample chat";
        if (!_readingPages && _session == null) ResetFeed();
        var probe = new PublicStreamProbe(ProbeHost, _paths);
        _lobby = new(CurrentLobbyOptions(), modules: _modules, probe: probe.Check);
        _discoverySession = new();
        LobbyStatus.Text = _lobby.Status;
        _status.Text = "VRCX discovery active";
        UpdateChannelControls();
        _ = MonitorLobby(_lobby, _discoverySession);
    }

    private void ClearSidebarLabels()
    {
        if (_lastLabelToken is { } token) _ = _bridge.SendLabels(new(token, [], []), CancellationToken.None);
        _lastLabelToken = null;
    }

    private void StopLobby()
    {
        if (_lobby == null) return;
        _discoverySession?.Cancel();
        _discoverySession = null;
        ClearSidebarLabels();
        foreach (var name in _lobby.Automatic.Where(LobbyChannel.IsTwitch))
        {
            _channels.Remove(name);
            if (!_closing) Moderate(ChatRemoval.ClearChannel(name, DateTimeOffset.MaxValue));
        }
        _lobby = null;
        foreach (var row in _viewerRooms.Values.Where(row => row.Automatic).ToArray()) RemoveViewer(row, manual: false);
        if (_closing) return;
        SetLobbyLabels([]);
        ShowLobbySetup();
        UpdateChannelControls();
    }

    private async Task MonitorLobby(LobbyDiscovery discovery, CancellationTokenSource session)
    {
        using (session)
        {
            var stop = session.Token;
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    try { await ScanLobby(discovery, stop); }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    {
                        LobbyStatus.Text = "Discovery will retry. " + ex.GetBaseException().Message;
                    }
                    await Task.Delay(4000, stop);
                }
            }
            catch (Exception) when (stop.IsCancellationRequested) { }
        }
    }

    private async Task ScanLobby(LobbyDiscovery discovery, CancellationToken stop)
    {
        if (discovery.Loading) return;
        int version = discovery.WorldVersion;
        var platforms = _modules.Names;
        if (platforms.Length == 0) return;
        bool upgradeNeeded = _legacyBridge && platforms is not ["Twitch"];
        if (upgradeNeeded)
        {
            LobbyStatus.Text = "Update the VRCX bridge and restart VRCX to discover other platforms.";
            if (!_modules.Twitch) return;
            platforms = ["Twitch"];
        }
        VrcxBridge.Snapshot snapshot;
        try { snapshot = await _bridge.ReadLobby(stop, discovery.CheckNotes, discovery.Sidebar, platforms); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
            or FormatException or ArgumentException or System.Text.Json.JsonException or InvalidDataException)
        {
            snapshot = new("restart");
        }
        stop.ThrowIfCancellationRequested();
        if (version != discovery.WorldVersion) return;
        var twitch = _modules.Twitch ? _waitingClient ?? (_twitch?.ConnectedRooms != null ? _twitch : null) : null;
        await discovery.Update(snapshot, Environment.TickCount64, twitch == null ? null : twitch.GetLiveChannels, stop);
        stop.ThrowIfCancellationRequested();
        if (version != discovery.WorldVersion) return;
        if (snapshot.State == "ready") discovery.ConfirmWorld(version);
        if (discovery.Labels(snapshot, Environment.TickCount64) is { } labels)
        {
            _lastLabelToken = labels.Token;
            await _bridge.SendLabels(labels, stop);
            stop.ThrowIfCancellationRequested();
        }
        if (version != discovery.WorldVersion) return;
        foreach (string key in discovery.Departures().Where(key => !LobbyChannel.IsTwitch(key)).ToArray())
            if (_viewerRooms.TryGetValue(key, out var row) && row.Automatic) RemoveViewer(row, manual: false);
        foreach (string key in discovery.Additions(_viewerRooms.Keys, int.MaxValue, viewers: true).ToArray())
            if (LobbyChannel.Viewer(key) is { } target && _modules.IsEnabled(target.Provider))
                AddViewer(target, automatic: true);

        ShowLobbySuggestions();
        SetLobbyLabels(discovery.Live.Where(LobbyChannel.IsTwitch));
        if (twitch != null && CanEditTwitchRooms && (twitch == _waitingClient || twitch == _twitch))
            await SyncTwitchRooms(discovery, twitch, stop);
        stop.ThrowIfCancellationRequested();
        if (!upgradeNeeded) LobbyStatus.Text = discovery.Status;
    }

    private async Task SyncTwitchRooms(LobbyDiscovery discovery, TwitchChat twitch, CancellationToken stop)
    {
        int version = discovery.WorldVersion;
        var rooms = twitch.ConnectedRooms;
        foreach (var login in discovery.Departures().Where(LobbyChannel.IsTwitch).ToArray())
        {
            await ChangeChannel(login, remove: true, automatic: true);
            stop.ThrowIfCancellationRequested();
            if (version != discovery.WorldVersion || rooms != twitch.ConnectedRooms || _chatCycle?.IsCancellationRequested == true) return;
        }
        foreach (var login in discovery.Additions(_channels, twitch.RoomLimit).ToArray())
        {
            bool added = await ChangeChannel(login, remove: false, automatic: true);
            stop.ThrowIfCancellationRequested();
            if (version != discovery.WorldVersion)
            {
                if (added) discovery.Suspend(login);
                return;
            }
            if (rooms != twitch.ConnectedRooms || _waitingForLobby) break;
            if (!added) discovery.JoinFailed(login, Environment.TickCount64);
        }
    }

    private (string Key, bool? Live)[] _suggestions = [];

    private void ShowLobbySuggestions()
    {
        var links = (_lobby?.ViewerLinks ?? []).Where(key => !_viewerRooms.ContainsKey(key)
                && LobbyChannel.Platform(key) == SelectedProvider && _modules.IsEnabled(SelectedProvider))
            .Select(key => (Key: key, Live: _lobby!.State(key))).Where(item => item.Live != false)
            .OrderByDescending(item => item.Live).ThenBy(item => item.Key).ToArray();
        if (_suggestions.SequenceEqual(links)) return;
        _suggestions = links;
        LobbySuggestions.Children.Clear();
        LobbySuggestions.Visibility = VisibleIf(links.Length > 0);
        if (links.Length == 0) return;
        LobbySuggestions.Children.Add(new TextBlock { Text = "From VRCX", Style = (Style)Root.Resources["SectionTitle"] });
        foreach (var (key, live) in links)
        {
            var target = LobbyChannel.Viewer(key)!;
            var button = new Button { Content = "+  " + target.Address + (live == true ? " · Live" : " · Unconfirmed") };
            button.Click += (_, _) =>
            {
                if (_lobby?.ViewerLinks.Contains(key) == true && _modules.IsEnabled(target.Provider)) AddViewer(target);
            };
            LobbySuggestions.Children.Add(button);
        }
    }

    private void SetLobbyLabels(IEnumerable<string> logins)
    {
        var catalog = FollowLabels.Lobby;
        if (catalog.SetEquals(logins)) return;
        catalog.Clear();
        catalog.UnionWith(logins);
        SelectedChannels.ItemsSource = null;
        SelectedChannels.ItemsSource = _channels;
        RefreshChannelChoices(liveChanged: true);
    }
}

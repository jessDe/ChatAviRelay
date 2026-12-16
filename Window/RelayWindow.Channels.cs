using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private readonly ObservableCollection<string> _channels = [];
    private string[] _recentChannels = [];
    private readonly List<string> _pendingHistory = [];
    private bool _refreshingChoices;
    private CancellationTokenSource? _followRequest;
    private long _nextFollowCheck;

    private void BindChannelControls()
    {
        _channel.TextSubmitted += (_, e) =>
        {
            e.Handled = true;
            string login = TwitchChat.NormalizeChannel(e.Text);
            if (!TwitchChat.ValidChannel(login)) return;
            SetChannelText(_channel, login);
            CommitArtwork();
            SaveSettings();
        };
        _channel.LostFocus += (_, _) =>
        {
            CommitArtwork();
            if (_pendingHistory.Count != 0) SaveSettings();
        };
        AddChannel.Click += async (_, _) => await CommitChannel();
        FollowButton.Click += async (_, _) =>
        {
            if (_followRequest != null) _followRequest.Cancel();
            else await LoadLiveFollows(interactive: true);
        };
        ChannelToAdd.DropDownOpened += (_, _) => _ = LoadLiveFollows();
        ResetLiveFollows();
    }

    private static void SetChannelText(ComboBox picker, string text)
    {
        picker.SelectedIndex = picker.Items.IndexOf(text);
        picker.Text = text;
    }

    // Edits are allowed before connecting, while waiting for VRCX and after
    // EventSub is ready. During a join or leave, its acknowledgment owns the list.
    private bool CanEditTwitchRooms =>
        _modules.Twitch && !_closing && _editingRooms == null && _session?.IsCancellationRequested != true &&
        _chatCycle?.IsCancellationRequested != true &&
        (_session == null || _eventsOnly || _waitingForLobby || _twitch?.ConnectedRooms != null);

    private void UpdateChannelControls()
    {
        bool editable = CanEditTwitchRooms;
        SelectedChannels.IsEnabled = ChannelToAdd.IsEnabled = editable;
        AddChannel.IsEnabled = editable || SelectedProvider != ChatProviders.Twitch;
        _test.IsEnabled = _session == null && !LiveChatRunning;

        // Both the button and sender logos reflect the configured rooms, including
        // quiet channels. Rewrap existing messages only when the logo policy changes.
        _twitchToggle.IsEnabled = _session?.IsCancellationRequested != true;
        var viewers = EnabledViewers.Select(row => row.Target.Provider);
        if (_platformIcons.SetPlatforms(_modules.Twitch && _channels.Count > 0, viewers) && _history.Latest != null)
            Preview();

        string action = _session != null || LiveChatRunning ? "Disconnect" : "Connect";
        _connect.Content = _platformIcons.Enabled ? action + " all" : action;
        JoinTwitch.Visibility = VisibleIf(LiveChatRunning && _session == null && CanConnectTwitch);
        WatchEvents.IsEnabled = _session == null && !LiveChatRunning && ViewerMode.IsChecked == true;
        FollowButton.IsEnabled = _session == null ||
            (!_session.IsCancellationRequested && (_waitingClient?.CanReadFollows == true ||
                _twitch is { ConnectedRooms: not null, CanReadFollows: true }));
        ShowPlatform();
    }

    private void CommitArtwork()
    {
        string login = SelectedRoom;
        if (!TwitchChat.ValidChannel(login) || login == _offlineArtwork) return;
        _offlineArtwork = login;
        RememberChannel(login);
    }

    private void RememberChannel(string login)
    {
        if (Portraits.For(login).NextLookup <= Environment.TickCount64) _nextFollowCheck = 0;
        _pendingHistory.Remove(login);
        _pendingHistory.Insert(0, login);
    }

    private async Task<bool> CommitChannel(bool startIfIdle = true)
    {
        var from = SelectedProvider;
        string draft = from == ChatProviders.Twitch ? ChannelToAdd.Text : _addresses[from].Text;
        if (string.IsNullOrWhiteSpace(draft)) return true;
        var target = ChatProviders.Parse(draft, from);
        if (target == null)
        {
            _status.Text = "Enter a supported live link or " + SelectedProvider.Example + ".";
            return false;
        }
        if (!_modules.IsEnabled(target.Provider))
        {
            _status.Text = $"Turn on {target.Provider.Name} in Modules to add this channel.";
            return false;
        }
        if (target.Provider != ChatProviders.Twitch)
        {
            if (!AddViewer(target)) return false;
            FinishEntry(from, target.Provider);
            if (startIfIdle && !LiveChatRunning) TryAutoConnect();
            return true;
        }
        string login = target.Address;
        if (!CanEditTwitchRooms) _status.Text = "Wait for Twitch to finish connecting.";
        else if (_channels.Contains(login)) _status.Text = $"#{login} is already selected.";
        else if (_channels.Count >= TwitchChat.MaxChatRooms) _status.Text = $"This connection supports up to {TwitchChat.MaxChatRooms} chat channels.";
        else
        {
            bool added = await ChangeChannel(login, remove: false);
            if (added)
            {
                FinishEntry(from, target.Provider);
                if (LiveChatRunning && _session == null) _ = ConnectTwitchAsync();
                else if (startIfIdle && !LiveChatRunning) TryAutoConnect();
            }
            return added;
        }
        if (from == ChatProviders.Twitch) ChannelToAdd.Focus(FocusState.Programmatic);
        else _addresses[from].Focus(FocusState.Programmatic);
        return false;
    }

    private async void RemoveChannel(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string login }) await ChangeChannel(login, remove: true);
    }

    private async Task<bool> ChangeChannel(string login, bool remove, bool automatic = false)
    {
        if (!CanEditTwitchRooms || _channels.Contains(login) != remove) return false;

        // EventSub closes the socket when its final room leaves. The local
        // session handles that case instead of sending a room unsubscribe.
        bool last = remove && _channels.Count == 1;
        if (!last && _twitch?.ConnectedRooms is { } rooms)
            return await ChangeSubscriptionAsync(rooms, login, remove, automatic);

        ApplyChannelChange(login, remove, automatic);
        if (last && _lobby != null) _chatCycle?.Cancel();
        else if (last && _session != null) DisconnectTwitch();
        else if (_eventsOnly) _status.Text = "Watching viewer events for #" + _channels[0];
        else _status.Text = remove ? $"Removed #{login}." : $"Added #{login}.";
        return true;
    }

    private async Task<bool> ChangeSubscriptionAsync(TwitchChat.RoomSubscriptions rooms, string login,
        bool remove, bool automatic)
    {
        _editingRooms = rooms;
        UpdateChannelControls();
        _status.Text = remove ? $"Removing #{login}…" : $"Joining #{login}…";
        try
        {
            if (remove)
            {
                // Commit when message delivery stops, even if releasing the
                // remaining event subscriptions takes longer.
                await rooms.RemoveChannel(login, () => ApplyChannelChange(login, remove, automatic));
            }
            else
            {
                var picture = await rooms.AddChannel(login);
                if (_closing || _twitch?.ConnectedRooms != rooms || (automatic && _lobby == null)) return false;
                ApplyChannelChange(login, remove, automatic);
                if (Uri.TryCreate(picture, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
                    Portraits.For(login).Update(url);
            }

            if (_closing || _twitch?.ConnectedRooms != rooms) return false;
            _status.Text = "Listening to " + _twitch.Selection + rooms.EventStatus;
            return true;
        }
        catch (Exception ex)
        {
            if (!_closing && _twitch?.ConnectedRooms == rooms && _session is { IsCancellationRequested: false })
                _status.Text = (remove ? $"Couldn’t remove #{login}. " : $"Couldn’t add #{login}. ") + ex.Message;
            return false;
        }
        finally
        {
            if (_editingRooms == rooms)
            {
                _editingRooms = null;
                if (!_closing) UpdateChannelControls();
            }
        }
    }

    private void ApplyChannelChange(string login, bool remove, bool automatic)
    {
        bool wasAutomatic = _lobby?.Automatic.Contains(login) == true;
        if (remove)
        {
            bool first = _channels[0] == login;
            _channels.Remove(login);
            _lobby?.Removed(login, !automatic);
            if (_session != null && (_channels.Count > 0 || _readingPages))
            {
                if (!_eventsOnly) Moderate(ChatRemoval.ClearChannel(login, DateTimeOffset.MaxValue));
                if (first && _channels.Count > 0 && ViewerMode.IsChecked == true)
                    SwitchViewerPages(_channels[0], _chatCycle?.Token ?? _session.Token);
            }
        }
        else
        {
            _channels.Add(login);
            if (automatic) _lobby!.Automatic.Add(login);
        }

        if (!automatic && !wasAutomatic) RememberChannel(login);
        UpdateChannelControls();
        if (automatic) RefreshChannelChoices();
        else SaveSettings();
    }

    private LiveFollowVisibility FollowLabels => (LiveFollowVisibility)Root.Resources["LiveFollowLabels"];
    private ChannelPortraitConverter Portraits => (ChannelPortraitConverter)Root.Resources["ChannelPortraits"];

    private void SetLiveFollows(string[] logins)
    {
        var catalog = FollowLabels.Logins;
        if (catalog.SetEquals(logins)) return;
        bool refreshRows = _channels.Any(login => catalog.Contains(login) != logins.Contains(login));
        catalog.Clear();
        catalog.UnionWith(logins);
        // The visibility converter runs at binding time. Keep list focus and scroll
        // position during edits, and only rebind when a selected Live label changes.
        if (refreshRows)
        {
            SelectedChannels.ItemsSource = null;
            SelectedChannels.ItemsSource = _channels;
        }
        RefreshChannelChoices(liveChanged: true);
    }

    private void ResetLiveFollows()
    {
        var previous = _followRequest;
        _followRequest = null;
        previous?.Cancel();
        _nextFollowCheck = 0;
        if (_session == null) SetLiveFollows([]);
        HideSignIn();
        FollowButton.Content = _twitchSignIn.Exists ? "Refresh live follows" : "Sign in to Twitch";
        if (_session == null) _connect.IsEnabled = true;
        UpdateChannelControls();
        FollowStatus.Text = _session != null ? "Connecting to Twitch…" : "Show live channels from your Twitch follows.";
    }

    private async Task LoadLiveFollows(bool interactive = false)
    {
        if (_closing || !_modules.Twitch) return;
        var connected = _waitingClient ?? _twitch;
        if (_session != null && (_session.IsCancellationRequested || (!_waitingForLobby && connected?.ConnectedRooms == null))) return;
        if (_followRequest != null || LivePane.Visibility != Visibility.Visible) return;
        if (connected is { CanReadFollows: false })
        {
            SetLiveFollows([]);
            FollowStatus.Text = "Type a channel or pick a saved one. Disconnect to grant access to live follows.";
            return;
        }
        if (!interactive && (Environment.TickCount64 < _nextFollowCheck || (connected == null && !_twitchSignIn.Exists))) return;
        using var request = _session == null ? new CancellationTokenSource() : CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        _followRequest = request;
        if (interactive && connected == null) _connect.IsEnabled = false;
        FollowButton.Content = "Cancel";
        FollowStatus.Text = "Checking live follows…";
        try
        {
            var twitch = connected ?? TwitchClient();
            void ShowGrant(Uri url, string code)
            {
                if (request.IsCancellationRequested || _closing) return;
                ShowAccount(twitch.AccountLogin);
                ShowSignIn(url, code);
                FollowStatus.Text = "Authorize the relay with your Twitch account.";
            }
            var live = await twitch.GetLiveFollows(interactive && connected == null ? ShowGrant : null, request.Token);
            if (request.IsCancellationRequested || _closing) return;
            ShowAccount(twitch.AccountLogin);
            HideSignIn();
            _connect.IsEnabled = true;
            SetLiveFollows(live ?? []);
            if (interactive && live != null)
            {
                SaveSettings();
                if (connected == null && AutoConnect.IsOn && !_autoPaused)
                {
                    TryAutoConnect();
                    if (request.IsCancellationRequested) return;
                }
            }
            FollowStatus.Text = live == null ? "Allow access to follows to see live channels here."
                : live.Length == 0 ? "None of your followed channels are live."
                : live.Length == 1 ? "1 followed channel is live." : $"{live.Length} followed channels are live.";
            if (live != null || twitch.AccountLogin != null)
            {
                var names = _channel.Items.Cast<string>().Append(SelectedRoom).Concat(_channels)
                    .Where(login => TwitchChat.ValidChannel(login) && Portraits.For(login).NextLookup <= Environment.TickCount64);
                try
                {
                    await twitch.LoadProfilePictures(names, (login, url) => Portraits.For(login).Update(url), request.Token);
                }
                catch (Exception ex) when (!request.IsCancellationRequested && ex is (System.Net.Http.HttpRequestException or IOException or OperationCanceledException))
                {
                    FollowStatus.Text += " Refresh to retry profile pictures.";
                }
            }
            if (!request.IsCancellationRequested)
                FollowButton.Content = live != null ? "Refresh live follows" : twitch.AccountLogin != null ? "Allow follow access" : "Sign in to Twitch";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_followRequest != request || _closing) return;
            SetLiveFollows([]);
            FollowStatus.Text = "Couldn’t load live follows. " + ex.Message;
            FollowButton.Content = "Retry live follows";
        }
        finally
        {
            if (_followRequest == request && !_closing)
            {
                _followRequest = null;
                _nextFollowCheck = Environment.TickCount64 + 60_000;
                if (request.IsCancellationRequested)
                {
                    FollowButton.Content = "Check live follows";
                    FollowStatus.Text = "Live follows check canceled.";
                }
                HideSignIn();
                if (_session == null) _connect.IsEnabled = true;
                UpdateForgetSignIn();
            }
        }
    }

    private void RefreshChannelChoices(bool liveChanged = false)
    {
        if (_refreshingChoices) return;
        _refreshingChoices = true;
        try
        {
            var choices = FollowLabels.Logins.Order(StringComparer.Ordinal).Concat(_recentChannels)
                .Concat(ChatArtwork.Current.Channels.Order(StringComparer.OrdinalIgnoreCase)).Distinct().ToArray();
            if (liveChanged || !choices.SequenceEqual(_channel.Items.Cast<string>()))
            {
                string primary = _channel.Text;
                _channel.ItemsSource = choices;
                SetChannelText(_channel, primary);
            }
            var available = (_lobby?.Live ?? []).Where(LobbyChannel.IsTwitch).Concat(choices).Distinct().Where(login => !_channels.Contains(login)).ToArray();
            if (liveChanged || !available.SequenceEqual(ChannelToAdd.Items.Cast<string>()))
            {
                string draft = ChannelToAdd.Text;
                ChannelToAdd.ItemsSource = available;
                SetChannelText(ChannelToAdd, _channels.Contains(TwitchChat.NormalizeChannel(draft)) ? "" : draft);
            }
        }
        finally { _refreshingChoices = false; }
    }
}

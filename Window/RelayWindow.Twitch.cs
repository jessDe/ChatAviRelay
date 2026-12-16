using System.Diagnostics;
using Microsoft.UI.Xaml;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    // One session covers every Twitch room. A viewer-only session can run without EventSub.
    private CancellationTokenSource? _session;
    private TwitchChat? _twitch;
    private TwitchChat.RoomSubscriptions? _editingRooms;
    private bool _eventsOnly;
    private Uri? _verification;

    private void BindTwitchControls()
    {
        _forgetSignIn.Click += (_, _) => ForgetSignIn();
        _connect.Click += async (_, _) => await ToggleLive();
        WatchEvents.IsEnabled = ViewerMode.IsChecked == true;
        ViewerMode.Click += (_, _) => ApplyTwitchOptions();
        WatchEvents.Click += async (_, _) => await ConnectTwitchAsync(eventsOnly: true);
        ShowViewerPages.Click += (_, _) => ViewerPanels.Visibility = VisibleIf(ShowViewerPages.IsChecked == true);
        _signIn.Click += (_, _) =>
        {
            if (_verification == null) return;
            try { Process.Start(new ProcessStartInfo(_verification.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { _status.Text = "Open twitch.tv/activate in your browser. " + ex.Message; }
        };
    }

    private void ApplyTwitchOptions()
    {
        SaveSettings();
        UpdateChannelControls();
        if (_eventsOnly && ViewerMode.IsChecked != true) DisconnectTwitch();
        else RestartTwitchRooms();
    }

    // Only the room listener owns EventSub subscriptions and viewer pages.
    // Rebuild these without dropping discovery, manual rooms or other platforms.
    private void RestartTwitchRooms()
    {
        if (_chatCycle == null || _session?.IsCancellationRequested != false) return;
        _status.Text = "Applying Twitch settings…";
        _chatCycle.Cancel();
        UpdateChannelControls();
    }

    private TwitchChat TwitchClient()
    {
        var client = new TwitchChat(TwitchChat.AppClientId, _channels, ChatArtwork.Current, _bots, _twitchSignIn)
        { RequestLiveFollows = true, SubscriptionAlerts = SubAlerts.IsChecked == true };
        if (ViewerMode.IsChecked != true)
        {
            client.OnHypeTrain = SetTrain;
            client.OnPoll = SetPoll;
        }
        return client;
    }

    private void ShowAccount(string? login)
    {
        AccountName.Text = string.IsNullOrEmpty(login) ? "Twitch account" : $"@{login}";
    }

    private void ShowSignIn(Uri url, string code)
    {
        if (!_modules.Twitch) return;
        Nav.SelectedItem = _platformPages[ChatProviders.Twitch];
        _verification = url;
        _signIn.Content = $"Open Twitch sign-in · {code}";
        _signIn.Visibility = Visibility.Visible;
    }

    private void HideSignIn()
    {
        _verification = null;
        _signIn.Visibility = Visibility.Collapsed;
    }

    private void UpdateForgetSignIn() =>
        _forgetSignIn.Visibility = VisibleIf(_session == null && _twitchSignIn.Exists);

    private void ForgetSignIn()
    {
        try
        {
            _twitchSignIn.Forget();
            ShowAccount(null);
            ResetLiveFollows();
            _status.Text = "Twitch sign-in forgotten on this PC.";
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) == 32)
        {
            _status.Text = "Another relay is updating this sign-in. Try again shortly.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = ex.Message; }
        UpdateForgetSignIn();
    }

    private void DisconnectTwitch()
    {
        if (_session == null) return;
        _connect.IsEnabled = false;
        _session.Cancel();
        UpdateChannelControls();
    }

    private async Task ConnectTwitchAsync(bool eventsOnly = false)
    {
        if (!_modules.Twitch || _session != null) return;
        if (eventsOnly && !await CommitChannel(startIfIdle: false)) return;

        if (_channels.Count == 0 && (eventsOnly || _lobby == null))
        {
            _status.Text = "Choose or type a Twitch channel first.";
            ChannelToAdd.Focus(FocusState.Programmatic);
            return;
        }

        using var session = new CancellationTokenSource();
        BeginTwitchSession(session, eventsOnly);
        try
        {
            if (eventsOnly) await WatchEventsOnlyAsync(session.Token);
            else await ListenToTwitchAsync(session.Token);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            if (!_closing) _status.Text = _readingPages ? "Twitch disconnected. Other chats are still running." : "Disconnected";
        }
        catch (Exception ex)
        {
            if (!_closing) _status.Text = ex.Message;
        }
        finally
        {
            session.Cancel();
            await EndTwitchSessionAsync();
        }
    }

    private void BeginTwitchSession(CancellationTokenSource session, bool eventsOnly)
    {
        _demo = false;
        SetTrain(null);
        SetPoll(null);
        PollTestButton.IsEnabled = false;
        TrainTestButton.IsEnabled = false;
        _test.Content = "Play sample chat";
        if (!_readingPages) ResetFeed();
        _session = session;
        _eventsOnly = eventsOnly;
        ShowTestTools();
        ResetLiveFollows();
        UpdateForgetSignIn();
        _skipped = 0;
        _test.IsEnabled = false;
        UpdateChannelControls();
        ShowAlertHint();
        _status.Text = "Connecting to Twitch…";
    }

    private async Task WatchEventsOnlyAsync(CancellationToken stop)
    {
        string channel = _channels[0];
        ViewerInfo.Visibility = Visibility.Visible;
        SwitchViewerPages(channel, stop);
        _twitchActive = true;
        FollowStatus.Text = "Watching events only. Connect to Twitch to read chat.";
        _status.Text = "Watching viewer events for #" + channel;
        ScheduleNext();
        await Task.Delay(Timeout.Infinite, stop);
    }

    private void RequestTwitchAuthorization(Uri url, string code)
    {
        if (_closing || !_modules.Twitch) return;
        ShowSignIn(url, code);
        _status.Text = "Open Twitch sign-in to authorize the relay.";
    }

    // One session may span several connections. Discovery can wait with zero
    // rooms and start a fresh connection when another streamer joins.
    private async Task ListenToTwitchAsync(CancellationToken stop)
    {
        int delaySeconds = 5;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (_channels.Count == 0)
                {
                    if (_lobby == null) return;
                    await WaitForLobbyChannel(RequestTwitchAuthorization, stop);
                }
                stop.ThrowIfCancellationRequested();
                await ListenToRoomsAsync(stop);
                delaySeconds = 5;
            }
            catch (Exception ex) when (!stop.IsCancellationRequested && TwitchChat.IsTransient(ex))
            {
                // TwitchChat retries established sockets. Startup can fail earlier,
                // while validating a saved login or looking up the first rooms.
                HideSignIn();
                _status.Text = $"Twitch unavailable. Retrying in {delaySeconds}s.";
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stop);
                delaySeconds = Math.Min(30, delaySeconds * 2);
            }
        }
        stop.ThrowIfCancellationRequested();
    }

    private async Task ListenToRoomsAsync(CancellationToken stop)
    {
        using var cycle = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _chatCycle = cycle;
        if (ViewerMode.IsChecked == true)
        {
            ViewerInfo.Visibility = Visibility.Visible;
            SwitchViewerPages(_channels[0], cycle.Token);
        }

        var twitch = TwitchClient();
        _twitch = twitch;
        var sink = new ChatSink(QueuePost, ModerateTwitch, state => ShowTwitchStatus(twitch, state)).Until(cycle.Token);
        var source = CreateTwitchSource(twitch, RequestTwitchAuthorization, cycle.Token);
        var listener = source.Listen(sink, cycle.Token);
        try
        {
            await listener;
        }
        catch (Exception) when (cycle.IsCancellationRequested && !stop.IsCancellationRequested)
        {
            // A settings change or removal of the final discovered room.
            ViewerInfo.Visibility = ViewerPanels.Visibility = Visibility.Collapsed;
            ShowViewerPages.IsChecked = false;
            SetTrain(null);
            SetPoll(null);
            ResetLiveFollows();
            if (_channels.Count == 0 && !_readingPages) ResetFeed();
        }
        finally
        {
            cycle.Cancel();
            _chatCycle = null;
            _twitch = null;
            _editingRooms = null;
            if (!_closing) UpdateChannelControls();

            // Discovery can fail before the listener finishes. Drain it before
            // opening another socket, preserving the original failure.
            await listener.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    private void ShowTwitchStatus(TwitchChat twitch, string state)
    {
        if (_closing) return;
        _twitchActive = true;
        ShowAccount(twitch.AccountLogin);
        HideSignIn();
        _status.Text = state;
        UpdateChannelControls();
        if (twitch.ConnectedRooms != null) _ = LoadLiveFollows();
        ScheduleNext();
    }

    private async Task EndTwitchSessionAsync()
    {
        _twitch = null;
        _editingRooms = null;
        _eventsOnly = false;
        if (_readingPages) ModerateTwitch(ChatRemoval.Room);
        if (_lobby != null)
        {
            foreach (string name in _lobby.Automatic.Where(LobbyChannel.IsTwitch).ToArray())
            {
                _channels.Remove(name);
                _lobby.Removed(name, manual: false);
            }
            if (!_modules.Names.Any(name => name != ChatProviders.Twitch.Name)) StopLobby();
        }
        await _viewerTask;
        _viewerSession?.Dispose();
        _viewerSession = null;
        _session = null;
        if (!_closing) RestoreTwitchControls();
    }

    private void RestoreTwitchControls()
    {
        ShowTestTools();
        if (_lobby == null) ShowLobbySetup();
        SetLobbyLabels([]);
        RefreshChannelChoices();
        _connect.IsEnabled = _test.IsEnabled = true;
        ShowAlertHint();
        WatchEvents.IsEnabled = ViewerMode.IsChecked == true;
        ViewerInfo.Visibility = Visibility.Collapsed;
        ViewerPanels.Visibility = Visibility.Collapsed;
        ShowViewerPages.IsChecked = false;
        HideSignIn();
        UpdateForgetSignIn();
        _twitchActive = false;
        SetTrain(null);
        SetPoll(null);
        PollTestButton.IsEnabled = true;
        TrainTestButton.IsEnabled = true;
        if (!_readingPages) ResetFeed();
        UpdateChannelControls();
        ResetLiveFollows();
        _ = LoadLiveFollows();
    }

    private IChatSource CreateTwitchSource(TwitchChat twitch, Action<Uri, string> authorize, CancellationToken stop)
    {
        var loading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? PartnerPicture(string login)
        {
            if (stop.IsCancellationRequested || !TwitchChat.ValidChannel(login)) return null;
            var portrait = Portraits.For(login);
            if (Environment.TickCount64 >= portrait.NextLookup && loading.Add(login))
                _ = LoadPartnerPicture(login, portrait);
            return portrait.Url?.AbsoluteUri;
        }

        async Task LoadPartnerPicture(string login, ChannelPortrait portrait)
        {
            try
            {
                try
                {
                    await twitch.LoadProfilePictures(new[] { login }, (_, url) => portrait.Update(url), stop);
                }
                catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or InvalidDataException or Newtonsoft.Json.JsonException or OperationCanceledException)
                {
                    if (stop.IsCancellationRequested) return;
                    portrait.RetryLookupLater();
                }
                // Retry a failed lookup only if a remaining message still needs it when we refresh.
                if (portrait.Url == null)
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, portrait.NextLookup - Environment.TickCount64)), stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            finally { loading.Remove(login); }
            if (_closing || stop.IsCancellationRequested) return;
            _refreshTiles = true;
            ScheduleNext();
        }

        return new TwitchSource(twitch, authorize, ChatArtwork.Current, kind => _alerts.For(kind),
            (data, sent, showOrigin, url, channel) =>
                FormatLive(data, sent, showOrigin || _readingPages, url, channel, PartnerPicture));
    }

    private ChatMessage FormatLive(Newtonsoft.Json.Linq.JToken data, DateTimeOffset sent, bool showOrigin, string? profileUrl,
        string channel, Func<string, string?> partnerPicture)
    {
        string room = TwitchChat.NormalizeChannel((string?)data["source_broadcaster_user_login"] ?? (string?)data["broadcaster_user_login"] ?? "");
        string? id = (string?)data["source_broadcaster_user_id"] ?? (string?)data["broadcaster_user_id"];
        ChatMessage Format()
        {
            _stream.ObserveRoom(room, id);
            return ChatMessage.FromEvent(data, ChatArtwork.Current, sent, _stream.Twitch, _stream.Word,
                showOrigin, () => _stream.ChannelIcon(string.IsNullOrWhiteSpace(profileUrl) ? partnerPicture(room) : profileUrl));
        }
        var post = Format();
        post.Channel = channel;
        _live.Add(post, Format);
        return post;
    }
}

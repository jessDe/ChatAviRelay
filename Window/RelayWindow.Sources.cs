using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private sealed class SourceRow(ChatTarget target, bool automatic)
    {
        public bool Automatic { get; } = automatic;
        public ChatTarget Target { get; } = target;
        public StackPanel Host { get; } = new() { Visibility = Visibility.Collapsed };
        public StackPanel Container { get; } = new() { Spacing = 3 };
        public TextBlock Status { get; } = new() { Text = "Ready", TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        public Button Retry { get; } = IconButton("\uE72C", "Reload " + target.Label, Visibility.Collapsed);
        public ToggleButton View { get; } = new() { Content = "View", VerticalAlignment = VerticalAlignment.Center };
        public bool ManualFansly => !Automatic && Target.Provider == ChatProviders.Fansly;
        public Button? CopyCode { get; set; }
        public string? PairingCode { get; set; }
        public CancellationTokenSource? Lifetime;
        public Task Listener = Task.CompletedTask;
    }

    private readonly Dictionary<string, SourceRow> _viewerRooms = new(StringComparer.Ordinal);
    private bool _readingPages, _twitchActive;
    private bool _active => _readingPages || _twitchActive;
    private bool LiveChatRunning => _lobby != null || _readingPages ||
        (_session is { IsCancellationRequested: false } && !_eventsOnly);
    private readonly Dictionary<ChatProvider, NavigationViewItem> _platformPages = new();
    private readonly Dictionary<ChatProvider, TextBox> _addresses = new();
    private ChatProvider SelectedProvider { get; set; } = ChatProviders.Twitch;

    private static Button IconButton(string glyph, string label, Visibility visibility = Visibility.Visible)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Visibility = visibility
        };
        AutomationProperties.SetName(button, label);
        return button;
    }

    private IconElement PlatformIcon(ChatProvider provider)
    {
        if (Root.Resources.TryGetValue(provider.Name + "Icon", out var icon) &&
            icon is DataTemplate template && template.LoadContent() is IconElement logo)
            return logo;
        return new SymbolIcon(Symbol.Message);
    }

    private void InitializeSources()
    {
        foreach (var provider in ChatProviders.All)
        {
            var page = new NavigationViewItem
            {
                Content = provider.Name,
                Tag = provider,
                Icon = PlatformIcon(provider)
            };
            _platformPages.Add(provider, page);
            // Insert directly below the Live chat header in registry order.
            Nav.MenuItems.Insert(_platformPages.Count, page);
            if (provider == ChatProviders.Twitch) continue;

            // Keep each draft in its own control, including when a join finishes on another page.
            var field = new TextBox { PlaceholderText = provider.Example, Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(field, provider.Name + " channel or stream link");
            field.KeyDown += async (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter) return;
                e.Handled = true;
                await CommitChannel();
            };
            _addresses.Add(provider, field);
            AddressFields.Children.Insert(0, field);
        }
        JoinTwitch.Click += async (_, _) => await ConnectTwitchAsync();
        DiscoverySettings.Click += (_, _) => Nav.SelectedItem = LobbyNav;
    }

    private void ShowPlatform()
    {
        var provider = SelectedProvider;
        bool twitch = provider == ChatProviders.Twitch;
        ChannelToAdd.Visibility = TwitchRooms.Visibility = TwitchOptions.Visibility =
            AccountCard.Visibility = TwitchPages.Visibility = VisibleIf(twitch);
        ViewerRoomsCard.Visibility = VisibleIf(!twitch);
        FanslyAccount.Visibility = VisibleIf(provider == ChatProviders.Fansly);
        DiscoveryCard.Visibility = VisibleIf(LobbyEnabled.IsOn);
        foreach (var (platform, field) in _addresses) field.Visibility = VisibleIf(platform == provider);

        // Only change visibility. The channel listeners and embedded browsers stay mounted.
        int count = twitch ? _channels.Count : 0;
        foreach (var row in _viewerRooms.Values)
        {
            bool visible = row.Target.Provider == provider && _modules.IsEnabled(provider);
            row.Container.Visibility = VisibleIf(visible);
            if (visible) count++;
        }
        int total = (_modules.Twitch ? _channels.Count : 0) + EnabledViewers.Count();
        ChannelsTitle.Text = count == 0 ? "Channels" : $"Channels ({count})";
        NoViewerRooms.Visibility = VisibleIf(count == 0);
        NoViewerRooms.Text = $"Add a {provider.Name} channel to see its chat status here.";
        AllChannelsCount.Text = total > count ? $"{total} across all platforms" : "";
        ChannelHint.Text = ChannelHintFor(provider, count);
        ArrangeLiveColumns(LiveColumns.ActualWidth);
        ShowLobbySuggestions();
    }

    private void ArrangeLiveColumns(double width)
    {
        // Give the embedded browser the full editor width when the user opens a room.
        bool viewing = _viewerRooms.Values.Any(row => row.Container.Visibility == Visibility.Visible &&
            row.Host.Visibility == Visibility.Visible);
        ArrangePairs(LiveColumns, viewing || width < PreviewSize.SectionColumnsWidth);
    }

    private string ChannelHintFor(ChatProvider provider, int count)
    {
        if (provider == ChatProviders.Twitch)
        {
            if (count > 0) return $"Polls and Hype Trains follow #{_channels[0]}.";
            if (_lobby != null) return "Discovery is active. You can also add a channel manually.";
            return LobbyEnabled.IsOn ? "Connect to discover channels, or add one manually."
                : "Add a Twitch channel to get started.";
        }
        if (provider == ChatProviders.Fansly)
            return "Only share chats you have permission to display. VRCX rooms use a guest profile.";
        return count > 0 ? "Use View to check the stream or sign in."
            : $"Add a {provider.Name} stream to include its chat in the shared feed.";
    }

    private void FinishEntry(ChatProvider from, ChatProvider destination)
    {
        if (from == ChatProviders.Twitch) SetChannelText(ChannelToAdd, "");
        else _addresses[from].Text = "";
        if (from != destination && _modules.IsEnabled(destination) && ReferenceEquals(Nav.SelectedItem, _platformPages[from]))
            Nav.SelectedItem = _platformPages[destination];
    }

    private bool AddViewer(ChatTarget target, bool restore = false, bool automatic = false)
    {
        var row = new SourceRow(target, automatic);
        if (!_viewerRooms.TryAdd(target.Key, row))
        {
            if (!restore) _status.Text = target.Label + " is already selected.";
            return false;
        }
        if (automatic) _lobby!.Automatic.Add(target.Key);
        BuildViewerRow(row);
        StreamRows.Children.Add(row.Container);
        if (restore) return true;
        if (!automatic) _status.Text = "Added " + target.Label + ".";
        if (LiveChatRunning) StartViewer(row);
        UpdateChannelControls();
        if (!automatic) SaveSettings();
        return true;
    }

    private void BuildViewerRow(SourceRow row)
    {
        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock
        {
            Text = row.Target.Address + (row.Automatic ? " · VRCX" : ""),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        header.Children.Add(label);

        var show = row.View;
        // Keep automatic rooms anonymous. An explicitly added room can use View to sign in.
        show.Visibility = VisibleIf(!row.Automatic);
        AutomationProperties.SetName(show, "Show viewer for " + row.Target.Label);
        show.Click += (_, _) =>
        {
            if (row.ManualFansly && FanslyMode.SelectedIndex == 1)
            {
                show.IsChecked = false;
                OpenFansly(row.Target.Page);
                return;
            }
            row.Host.Visibility = VisibleIf(show.IsChecked == true);
            ArrangeLiveColumns(LiveColumns.ActualWidth);
        };

        ToolTipService.SetToolTip(row.Retry, "Reload this viewer");
        row.Retry.Click += (_, _) =>
        {
            if (!_readingPages) return;
            row.Lifetime?.Cancel();
            StartViewer(row);
        };

        var remove = IconButton("\uE711", "Remove " + row.Target.Label);
        remove.Click += (_, _) => RemoveViewer(row);
        foreach (var button in new FrameworkElement[] { show, row.Retry, remove })
        {
            Grid.SetColumn(button, header.ColumnDefinitions.Count);
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(button);
        }
        row.Container.Children.Add(header);
        row.Container.Children.Add(row.Status);
        if (row.ManualFansly) AddFanslyPairing(row);
        row.Container.Children.Add(row.Host);
    }

    private void StartViewer(SourceRow row)
    {
        if (!_modules.IsEnabled(row.Target.Provider)) return;
        _readingPages = true;
        ScheduleNext();
        var source = new CancellationTokenSource();
        row.Lifetime = source;
        var token = source.Token;
        row.Retry.Visibility = Visibility.Visible;
        row.Status.Text = "Connecting…";
        // Rapid disconnect/reconnect must release the old WebView before making another.
        row.Listener = Listen(row.Listener);
        async Task Listen(Task previous)
        {
            try
            {
                await previous;
                token.ThrowIfCancellationRequested();
                var feed = new ViewerFeed(row.Target, _bots, _stream.ViewerEmote,
                    (message, format) => _live.Add(message, format),
                    () => _viewerRooms.Values.Count(other => other.Target.Provider == row.Target.Provider) > 1,
                    _stream, OnArtworkChanged);
                var sink = new ChatSink(QueuePost, Moderate, state =>
                {
                    if (row.Status.Text != state) row.Status.Text = state;
                }).Until(token);
                string profile = row.Automatic ? _paths.PublicPages(row.Target.Provider) : _paths.ChatPages(row.Target.Provider);
                IChatSource reader = row.ManualFansly && FanslyMode.SelectedIndex == 1
                    ? new FanslyTabSource(row.Target, feed, code => ShowPairing(row, code))
                    : new ViewerSource(row.Target, row.Host, feed, profile);
                await reader.Listen(sink, token);
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (Exception ex) { row.Status.Text = "Could not open chat. " + ex.GetBaseException().Message; }
            finally
            {
                // A reload can already own this row while the old listener unwinds.
                if (row.Lifetime == source) row.Lifetime = null;
                source.Dispose();
            }
        }
    }

    private void RemoveViewer(SourceRow row, bool manual = true)
    {
        if (!_viewerRooms.Remove(row.Target.Key)) return;
        _lobby?.Removed(row.Target.Key, manual);
        StopViewer(row, clearChat: _readingPages);
        StreamRows.Children.Remove(row.Container);
        CheckRemainingViewers();
        UpdateChannelControls();
        if (!row.Automatic) SaveSettings();
    }

    private void StopViewer(SourceRow row, bool clearChat)
    {
        row.Lifetime?.Cancel();
        row.Retry.Visibility = Visibility.Collapsed;
        row.Status.Text = "Ready";
        if (clearChat) Moderate(ChatRemoval.ClearChannel(row.Target.Key, DateTimeOffset.MaxValue));
    }

    private void CheckRemainingViewers()
    {
        if (!_readingPages || EnabledViewers.Any()) return;
        _readingPages = false;
        if (_session != null || _lobby != null) return;
        ResetFeed();
        _status.Text = "Disconnected";
    }

    private void StopViewers()
    {
        _readingPages = false;
        foreach (var row in _viewerRooms.Values) StopViewer(row, clearChat: false);
    }

    private bool _ready, _autoPaused;

    private void TryAutoConnect()
    {
        if (!_ready || _closing || _autoPaused || !AutoConnect.IsOn || _demo || _eventsOnly) return;
        StartConnections(automatic: true);
    }

    private async Task ToggleLive()
    {
        if (_session != null || LiveChatRunning)
        {
            // Keep a deliberate disconnect in effect across edits and tab changes.
            _autoPaused = true;
            StopViewers();
            StopLobby();
            if (_session != null) DisconnectTwitch();
            else { ResetFeed(); _status.Text = "Disconnected"; UpdateChannelControls(); }
            return;
        }
        if (!await CommitChannel(startIfIdle: false)) return;
        _autoPaused = false;
        StartConnections(automatic: false);
    }

    // Only explicit Connect may submit a draft or ask for a first Twitch login.
    // A missing login or bridge must not block other saved platforms.
    private void StartConnections(bool automatic)
    {
        bool twitch = _modules.Twitch && (!automatic || _twitchSignIn.Exists);
        bool discover = LobbyEnabled.IsOn && (twitch || _modules.Names.Any(n => n != ChatProviders.Twitch.Name));
        if (discover && _lobby == null && EnsureBridge()) StartLobby();

        if (!_readingPages && EnabledViewers.Any())
        {
            _demo = false;
            _test.Content = "Play sample chat";
            if (_session == null && _lobby == null) ResetFeed();
            foreach (var row in EnabledViewers.ToArray()) StartViewer(row);
            _status.Text = "Live chat started. See each channel for its status.";
            UpdateChannelControls();
            ScheduleNext();
        }
        if (twitch && CanConnectTwitch && _session == null)
            _ = ConnectTwitchAsync();
        else if (!LiveChatRunning && !discover && !automatic)
        {
            _status.Text = "Add a channel to connect.";
            if (SelectedProvider == ChatProviders.Twitch) ChannelToAdd.Focus(FocusState.Programmatic);
            else _addresses[SelectedProvider].Focus(FocusState.Programmatic);
        }
    }

    private void ModerateTwitch(ChatRemoval removal)
    {
        if (_closing) return;
        // A Twitch-wide clear must leave messages from viewer platforms intact.
        if (removal == ChatRemoval.Room && _readingPages)
        {
            foreach (var login in _channels) Moderate(ChatRemoval.ClearChannel(login, DateTimeOffset.MaxValue));
        }
        else Moderate(removal);
    }
}

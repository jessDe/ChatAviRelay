using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace ChatAvi;

// All partials run on the window dispatcher. This file owns startup, navigation and shutdown.
public sealed partial class RelayWindow : Window
{
    private readonly RelayPaths _paths;
    private readonly TwitchSignInStore _twitchSignIn;
    private bool _closing;

    public RelayWindow() : this(RelayPaths.Default) { }

    internal RelayWindow(RelayPaths paths)
    {
        _paths = paths;
        _settings = new RelaySettingsStore(paths.SettingsFile);
        _twitchSignIn = new TwitchSignInStore(paths, TwitchChat.AppClientId);
        InitializeComponent();
        ConfigureWindow(this, Root, WindowHeader);
        WindowHeader.PaneToggleRequested += (_, _) => Nav.IsPaneOpen = !Nav.IsPaneOpen;
        _clock = DispatcherQueue.CreateTimer();
        _clock.IsRepeating = false;
        _clock.Tick += (_, _) => Tick();
        _stream = new StreamedEmotes(paths.EmoteTiles, UsesTile, OnArtworkChanged);
        _platformIcons = new PlatformIcons(_stream.PlatformIcon);
        _preview = new FeedPreview(_history, FeedImage, _stream);
        _preview.Poll = _pollFeed;

        // Build the controls before restoring saved rooms. Attach change handlers
        // afterwards so initial selections cannot overwrite the user's settings.
        InitializeChoices();
        InitializeSources();
        LoadSettings();
        InitializeModules();
        InitializeLobby();
        _offlineArtwork = SelectedRoom;
        RefreshChannelChoices();

        BindChannelControls();
        SetStreamQuality();
        _bots.Set(_ignoredBots.Text);
        _bots.SetBannedWords(BannedWords.Text);
        ApplyTheme();
        BindThemePicker();
        BindOutputPort();
        BindAvatarControls();
        BindAvatarStatus();
        InitializeSliderInput();
        InitializeSupport();
        UpdateForgetSignIn();
        ArtworkChannels.Text = "Built-in emotes from " + string.Join(", ", ChatArtwork.Current.Channels) + ".";

        BindNavigation();
        BindSettings();
        BindTwitchControls();
        BindFanslyControls();
        BindOfflineTools();
        BindEventTests();
        ClearButton.Click += (_, _) =>
        {
            ResetFeed();
            if (_session == null && !_demo) _status.Text = "Chat cleared.";
        };
        BindPreviewDivider();
        Footer.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width != e.PreviousSize.Width) ArrangeFooter(e.NewSize.Width);
        };
        Root.Loaded += StartRelay;
        Closed += (_, _) => CloseRelay();

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        double scale = Win32InteropDpi();
        AppWindow.Resize(new SizeInt32(Math.Min(area.WorkArea.Width, (int)(1280 * scale)), Math.Min(area.WorkArea.Height, (int)(800 * scale))));
        Preview();
    }

    private void StartRelay(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= StartRelay;
        _ready = true;
        TryAutoConnect();
        if (LiveChatRunning)
        {
            // Land on the active controls instead of disabled offline tests.
            var platform = _session != null ? ChatProviders.Twitch
                : EnabledViewers.FirstOrDefault()?.Target.Provider ?? ChatProviders.All.First(_modules.IsEnabled);
            Nav.SelectedItem = _platformPages[platform];
        }
        else if (SelectedProvider == ChatProviders.Twitch) _ = LoadLiveFollows();
    }

    // A tile may finish on a download thread. Reformat visible posts on the
    // next scheduler pass so a batch of downloads only needs one refresh.
    private void OnArtworkChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing) return;
            _refreshTiles = true;
            _preview.Invalidate();
            ScheduleNext();
        });
    }

    private void InitializeChoices()
    {
        var artwork = ChatArtwork.Current;
        Portraits.Load(artwork, _preview.IconAtlas);
        _channel.ItemsSource = artwork.Channels.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        SetChannelText(_channel, artwork.Channels[0]);
        SelectedChannels.ItemsSource = _channels;
        _effect.ItemsSource = new EffectChoice[] { new("None", ChatEffect.None), new("Gigantify an Emote", ChatEffect.Gigantify),
            new("Emote Party", ChatEffect.EmoteParty), new("Rainbow Eclipse", ChatEffect.RainbowEclipse),
            new("Cosmic Abyss", ChatEffect.CosmicAbyss), new("Highlight", ChatEffect.Highlight) };
        _effect.SelectedIndex = 0;
        ThemePicker.ItemsSource = PublicThemes.Labels;
        ThemePicker.SelectedIndex = PublicThemes.IndexOf(ChatTheme.Classic);
        _ignoredBots.Text = ChatBotFilter.Defaults;
    }

    private void BindNavigation()
    {
        TestTabs.SelectionChanged += (_, _) => ShowTestTools();
        ShowTestTools();
        Nav.SelectionChanged += (_, e) =>
        {
            if (e.SelectedItem is NavigationViewItem page) ShowPage(page);
        };
        Nav.SelectedItem = OfflineNav;
        EditOutput.Click += (_, _) => Nav.SelectedItem = SettingsNav;
    }

    private void BindThemePicker()
    {
        ThemePicker.SelectionChanged += (_, _) =>
        {
            if (ThemePicker.SelectedIndex < 0) return;
            _slider.CancelDrag();
            var before = _preview.Theme;
            ApplyTheme();
            if (FeedLayout.NeedsRewrap(before, _preview.Theme)) ReformatHistory();
            else Preview();
            _themePending = true;
            ScheduleNext();
            if (!_loadingProfile)
            {
                CaptureAvatarProfile();
                SaveSettings();
            }
        };
    }

    private double Win32InteropDpi()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        return GetDpiForWindow(hwnd) / 96d;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // Let WinUI manage drag regions, the system menu and caption hit testing.
    // The title bar and sidebar share the same backdrop outside the content layer.
    private static void ConfigureWindow(Window window, Grid root, TitleBar header)
    {
        string icon = Path.Combine(AppContext.BaseDirectory, "Relay.ico");
        window.AppWindow.SetIcon(icon);
        header.IconSource = new ImageIconSource
        {
            ImageSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(icon))
        };
        if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            window.SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        else
            root.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];

        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(header);
        window.AppWindow.TitleBar.PreferredTheme = TitleBarTheme.Dark;
    }

    private void ShowPage(NavigationViewItem item)
    {
        PageTitle.Text = item.Content.ToString();
        SettingsPane.Visibility = VisibleIf(item == SettingsNav);
        ModulesPane.Visibility = VisibleIf(item == ModulesNav);
        var provider = item.Tag as ChatProvider;
        LivePane.Visibility = _connect.Visibility = VisibleIf(provider != null);
        OfflinePane.Visibility = VisibleIf(item == OfflineNav);
        AvatarPane.Visibility = VisibleIf(item == AvatarNav);
        LobbyPane.Visibility = VisibleIf(item == LobbyNav);
        EditorScroll.ChangeView(null, 0, null, true);
        if (provider == null) return;
        SelectedProvider = provider;
        UpdateChannelControls();
        if (_ready && provider == ChatProviders.Twitch) _ = LoadLiveFollows();
    }

    private void LayoutSections(object sender, SizeChangedEventArgs args)
    {
        double width = args.NewSize.Width;
        if (width <= 0 || width == args.PreviousSize.Width) return;
        if (ReferenceEquals(sender, LiveColumns)) ArrangeLiveColumns(width);
        else if (ReferenceEquals(sender, ModuleRows)) ArrangePairs(ModuleRows, width < 470);
        else ArrangePairs((Grid)sender, width < PreviewSize.SectionColumnsWidth);
    }

    private void LayoutFields(object sender, SizeChangedEventArgs args) =>
        ArrangePairs((Grid)sender, args.NewSize.Width < 280);

    private static void ArrangePairs(Grid grid, bool stacked)
    {
        // Reposition existing controls so changing width keeps drafts, focus and browser sessions.
        int rows = stacked ? grid.Children.Count : (grid.Children.Count + 1) / 2;
        if (grid.RowDefinitions.Count == rows) return;
        while (grid.RowDefinitions.Count > rows)
            grid.RowDefinitions.RemoveAt(grid.RowDefinitions.Count - 1);
        while (grid.RowDefinitions.Count < rows)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowSpacing = 12;
        for (int i = 0; i < grid.Children.Count; i++)
        {
            var item = (FrameworkElement)grid.Children[i];
            Grid.SetRow(item, stacked ? i : i / 2);
            Grid.SetColumn(item, stacked ? 0 : i % 2);
            Grid.SetColumnSpan(item, stacked ? 2 : 1);
        }
    }

    // Keep the avatar controls together even when the preview stacks below the editor.
    private void ArrangeFooter(double width)
    {
        bool compact = width < 930;
        bool narrow = width < 530;
        Grid.SetRow(AvatarBar, compact ? 1 : 0);
        Grid.SetColumn(AvatarBar, compact ? 0 : 1);
        Grid.SetColumnSpan(AvatarBar, compact ? 3 : 1);
        Grid.SetColumnSpan(RelayActivity, compact ? 2 : 1);
        Footer.RowSpacing = compact ? 6 : 0;
        Grid.SetColumn(AvatarActions, narrow ? 0 : 1);
        Grid.SetRow(AvatarActions, narrow ? 1 : 0);
        AvatarBar.RowSpacing = narrow ? 6 : 0;
        // A chat row echo must not move Switch and Resync under the pointer.
        EditOutput.Width = Math.Min(238, width * .55);
    }

    private void ApplyTheme()
    {
        _preview.Theme = PublicThemes.At(ThemePicker.SelectedIndex);
        _preview.Invalidate();
    }

    private void CloseRelay()
    {
        bool hadPages = _readingPages;
        _closing = true;
        _fanslyWindow?.Close();
        _updateCheck?.Cancel();
        StopViewers();
        StopLobby();
        _portCheck.Stop();
        _recoveryTimer.Stop();
        _sliderInput?.Dispose();
        if (ShowPlayerNumbers.IsChecked == true) TrySend(ChatPackets.Picker(FollowPoint.Off));
        if (NeedsLayoutRefresh)
            TrySend(ChatPackets.Feed(_history, _useLayoutB ? ChatPackets.LayoutA : ChatPackets.LayoutB, _pollFeed, _preview.Theme));
        _followRequest?.Cancel();
        CommitArtwork();
        if (_filtersChanged || _previewSizeChanged || _pendingHistory.Count != 0) SaveSettings();
        _clock.Stop();
        _session?.Cancel();
        if (hadPages || _active || _demo || _manualOutput || _poll != null || _pollFeed.Pending)
        {
            _history.Clear();
            TrySend(ChatPackets.Feed(_history, ChatPackets.ClearSlot));
        }
        if (_trainSchedule.NeedsStop) TrySendTrain(null);
        _preview.Dispose();
        _stream.Dispose();
        _osc.Dispose();
    }
}

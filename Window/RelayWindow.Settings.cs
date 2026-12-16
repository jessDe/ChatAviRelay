using Microsoft.UI.Xaml;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private readonly RelaySettingsStore _settings;
    private readonly ChatBotFilter _bots = new();
    private bool _filtersChanged;
    private int _rowsPerSecond = RelaySettings.DefaultRowsPerSecond;

    private void BindSettings()
    {
        AutoConnect.Toggled += (_, _) =>
        {
            SaveSettings();
            if (!AutoConnect.IsOn) return;
            _autoPaused = false;
            TryAutoConnect();
        };
        StreamQuality.SelectionChanged += (_, _) => { SetStreamQuality(); SaveSettings(); };
        _speed.ValueChanged += (_, e) =>
        {
            int value = double.IsFinite(e.NewValue) ? (int)Math.Clamp(Math.Round(e.NewValue), 1, int.MaxValue) : _rowsPerSecond;
            if (_speed.Value != value) _speed.Value = value;
            if (_rowsPerSecond == value) return;
            _rowsPerSecond = value;
            UpdateOutputDescription();
            ScheduleNext();
            SaveSettings();
        };
        _ignoredBots.TextChanged += (_, _) => { _bots.Set(_ignoredBots.Text); _filtersChanged = true; };
        BannedWords.TextChanged += (_, _) => { _bots.SetBannedWords(BannedWords.Text); _filtersChanged = true; };
        _ignoredBots.LostFocus += SaveFilters;
        BannedWords.LostFocus += SaveFilters;
    }

    private void SaveFilters(object sender, RoutedEventArgs args)
    {
        if (_filtersChanged) SaveSettings();
    }

    private void LoadSettings()
    {
        RelaySettings? settings;
        try { settings = _settings.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = "Could not read settings. Using defaults.";
            return;
        }

        if (settings == null) return;
        _previewSize = settings.PreviewSize;
        _avatarProfiles = settings.AvatarProfiles ?? new();
        _modules = new ChatModules(settings.EnabledModules);
        FanslyMode.SelectedIndex = settings.FanslyBrowserTab ? 1 : 0;
        ThemePicker.SelectedIndex = PublicThemes.IndexOf(settings.Theme);
        string artwork = TwitchChat.NormalizeChannel(settings.Channel ?? "");
        if (TwitchChat.ValidChannel(artwork)) SetChannelText(_channel, artwork);
        _recentChannels = settings.ChannelHistory().ToArray();
        foreach (string login in settings.TwitchRooms()) _channels.Add(login);
        foreach (var key in settings.LiveSources ?? [])
            if (ChatProviders.Restore(key) is { } target) AddViewer(target, restore: true);
        _ignoredBots.Text = settings.IgnoredBots ?? ChatBotFilter.Defaults;
        BannedWords.Text = settings.BannedWords ?? "";
        AutoConnect.IsOn = settings.AutoConnect;
        ViewerMode.IsChecked = settings.ViewerEvents;
        SubAlerts.IsChecked = settings.SubscriptionAlerts ?? _channels.Count <= 60;
        _alerts = settings.Alerts ?? new();
        if (settings.Lobby is { } lobby) RestoreLobby(lobby);

        if (Enum.IsDefined(settings.StreamQuality)) StreamQuality.SelectedIndex = (int)settings.StreamQuality;
        if (Osc.OscSender.ParseAddress(settings.OscAddress) is { } address) _osc.Address = address;
        if (settings.OscPort is >= 1 and <= ushort.MaxValue) _osc.Port = settings.OscPort;
        if (settings.SliderPort is >= 0 and <= ushort.MaxValue) _sliderPort = settings.SliderPort;
        _autoSliderPort = settings.AutoSliderPort ?? _sliderPort == ThemeSliderInput.DefaultPort;
        if (settings.RowsPerSecond >= 1) _rowsPerSecond = settings.RowsPerSecond;
        _speed.Value = _rowsPerSecond;
    }

    private void SetStreamQuality()
    {
        var mode = (EmoteStreaming)StreamQuality.SelectedIndex;
        if (!Enum.IsDefined(mode)) return;
        _streamModeChanged |= mode != _stream.Mode;
        _stream.SetMode(mode);
        StreamDescription.Text = mode switch
        {
            EmoteStreaming.Off => "Channel icons and built-in emotes still work. Other emotes appear as text.",
            EmoteStreaming.HighQuality => "Channel icons load first. Each 64 × 64 custom emote uses four of the eight shared image slots.",
            _ => "Chat comes first, then channel icons. Each image uses one of eight slots."
        };
    }

    private RelaySettings CaptureSettings() => new()
    {
        Channel = _offlineArtwork,
        Channels = _channels.Where(login => _lobby?.Automatic.Contains(login) != true).ToArray(),
        RecentChannels = _recentChannels,
        EnabledModules = _modules.Names,
        LiveSources = _viewerRooms.Values.Where(row => !row.Automatic).Select(row => row.Target.Key).ToArray(),
        OscAddress = _osc.Address.ToString(),
        OscPort = _osc.Port,
        SliderPort = _sliderPort,
        AutoSliderPort = _autoSliderPort,
        RowsPerSecond = _rowsPerSecond,
        PreviewSize = _previewSize,
        StreamQuality = _stream.Mode,
        Theme = _preview.Theme,
        AvatarProfiles = _avatarProfiles,
        IgnoredBots = _ignoredBots.Text,
        BannedWords = BannedWords.Text,
        AutoConnect = AutoConnect.IsOn,
        FanslyBrowserTab = FanslyMode.SelectedIndex == 1,
        ViewerEvents = ViewerMode.IsChecked == true,
        SubscriptionAlerts = SubAlerts.IsChecked == true,
        Alerts = _alerts,
        Lobby = CurrentLobbyOptions()
    };

    private void SaveSettings()
    {
        try
        {
            _recentChannels = _settings.Save(CaptureSettings(), _pendingHistory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"UDP {_osc.Port} is active. Settings could not be saved.";
            return;
        }

        _pendingHistory.Clear();
        _filtersChanged = false;
        _previewSizeChanged = false;
        if (!_closing) RefreshChannelChoices();
    }
}

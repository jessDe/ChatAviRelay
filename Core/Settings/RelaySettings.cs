namespace ChatAvi;

// Stored as integers in relay.json. Keep these values stable across releases.
internal enum EmoteStreaming { Off = 0, Standard = 1, HighQuality = 2 }

internal sealed record RelaySettings
{
    internal const int DefaultRowsPerSecond = 4;
    public string OscAddress { get; init; } = "127.0.0.1";
    public int OscPort { get; init; } = Osc.OscSender.DefaultPort;
    public int SliderPort { get; init; } = ThemeSliderInput.DefaultPort;
    public bool? AutoSliderPort { get; init; }
    public int RowsPerSecond { get; init; } = DefaultRowsPerSecond;
    public PreviewSize PreviewSize { get; init; }
    public EmoteStreaming StreamQuality { get; init; } = EmoteStreaming.Standard;
    public ChatTheme Theme { get; init; } = ChatTheme.Classic;
    public Dictionary<string, AvatarProfile> AvatarProfiles { get; init; } = new();
    public string IgnoredBots { get; init; } = ChatBotFilter.Defaults;
    public string BannedWords { get; init; } = "";
    public bool AutoConnect { get; init; } = true;
    public bool FanslyBrowserTab { get; init; }
    public bool ViewerEvents { get; init; } = true;
    public bool? SubscriptionAlerts { get; init; }
    public AlertSettings? Alerts { get; init; }
    public LobbyOptions? Lobby { get; init; }
    // A missing list means first launch or an older profile. An empty list
    // is an explicit choice to use only the offline tools.
    public string[]? EnabledModules { get; init; }
    public string[]? LiveSources { get; init; }
    public string[]? RecentChannels { get; init; }

    // Channel doubles as the offline artwork selection. Only older files
    // without Channels should use it to reconstruct the live channel list.
    public string Channel { get; init; } = "";
    public string[]? Channels { get; init; }
    public string SecondChannel { get; init; } = "";
    public string[]? AdditionalChannels { get; init; }

    public IEnumerable<string> TwitchRooms()
    {
        if (Channels != null) return ValidLogins(Channels);
        var extra = AdditionalChannels ?? [SecondChannel];
        return ValidLogins(extra.Prepend(Channel));
    }

    public IEnumerable<string> ChannelHistory() =>
        ValidLogins((RecentChannels ?? []).Append(Channel).Concat(TwitchRooms()));

    private static IEnumerable<string> ValidLogins(IEnumerable<string> names) =>
        names.Select(name => TwitchChat.NormalizeChannel(name ?? ""))
            .Where(TwitchChat.ValidChannel)
            .Distinct(StringComparer.Ordinal);
}

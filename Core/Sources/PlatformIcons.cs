namespace ChatAvi;

internal sealed class PlatformIcons(Func<ChatProvider, string?> icon)
{
    private readonly Dictionary<ChatMessage, string> edits = new();
    private readonly Dictionary<ChatProvider, string> marks = new();

    // Twitch uses a bare login. Viewer room keys are namespaced, and local posts have no room.
    internal static ChatProvider? Provider(ChatMessage post)
    {
        string channel = post.Channel;
        if (channel.Length == 0) return null;
        int colon = channel.IndexOf(':');
        if (colon < 0) return ChatProviders.Twitch;
        foreach (var provider in ChatProviders.All)
            if (channel.AsSpan(0, colon).SequenceEqual(provider.Name)) return provider;
        return null;
    }

    private string Prefix(ChatProvider provider) => icon(provider) ?? $"[{provider.Tag}] ";

    internal bool Enabled { get; private set; }

    // Count configured platforms once per channel-list change. Quiet rooms still count.
    internal bool SetPlatforms(bool hasTwitch, IEnumerable<ChatProvider> viewers)
    {
        ChatProvider? first = hasTwitch ? ChatProviders.Twitch : null;
        bool mixed = false;
        foreach (var provider in viewers)
        {
            first ??= provider;
            if (provider != first) { mixed = true; break; }
        }
        if (Enabled == mixed) return false;
        Enabled = mixed;
        return true;
    }

    internal void Prepare(ChatMessage post) =>
        post.PlatformPrefix = Enabled && Provider(post) is { } provider ? Prefix(provider) : "";

    internal bool Refresh(FeedHistory history, ChatMessage? incomplete,
        Func<ChatMessage, string, IEnumerable<FeedRow>> wrap)
    {
        // Rewrap only senders whose decoration changed. Never reinsert the untransmitted
        // tail of a partially sent post, or a header which has already scrolled away.
        edits.Clear();
        marks.Clear();
        for (int row = 0; row < FeedLayout.Rows; row++)
        {
            var line = history.Lines[history.SlotAt(row)];
            if (line.IsContinuation || line.ChannelLabel || history.OwnerAt(row) is not { } post ||
                post == incomplete || Provider(post) is not { } provider) continue;
            if (!marks.TryGetValue(provider, out var prefix))
                marks[provider] = prefix = Enabled ? Prefix(provider) : "";
            if (prefix != post.PlatformPrefix) edits[post] = prefix;
        }
        if (edits.Count == 0) return false;
        return history.RefreshArtwork(post =>
        {
            if (!edits.TryGetValue(post, out string? prefix)) return false;
            post.PlatformPrefix = prefix;
            return true;
        }, wrap);
    }

    // Pre-rasterized 16x16 palette indices, one hex pair per pixel (D8 = transparent).
    // Simple Icons paths in RelayWindow.xaml, plus Fansly's own 16px favicon.
    // Encode using the same single-bank format as channel artwork, even with emotes off.
    internal static byte[]? Pixels(string tag)
    {
        string? tile = tag switch
        {
            "TW" => // Twitch
                "D8D8D8777777777777777777777777D8D8D87777A7D7D7D7D7D7D7D7D7AD77D8" +
                "D8777777A7D7D7D7D7D7D7D7D7AD77D8D8777777A7D7D7D17DD7D77DD7AD77D8" +
                "D8777777A7D7D7AD7DD7D777D7AD77D8D8777777A7D7D7AD7DD7D777D7AD77D8" +
                "D8777777A7D7D7D1A7D7D7A7D7AD77D8D8777777A7D7D7D7D7D7D7D7D7A777D8" +
                "D8777777A7D7D7D7D7D7D7D7AD7777D8D87777777DADADD7D7ADADA77777D8D8" +
                "D8777777777777D7A777777777D8D8D8D87777777777777D77777777D8D8D8D8" +
                "D877777777777777777777D8D8D8D8D8D8D8D8D8777777D8D8D8D8D8D8D8D8D8" +
                "D8D8D8D8D877D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8",
            "YT" => // YouTube
                "D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8" +
                "D8D8D8B5B5B5B5B5B5B5B5B5B5D8D8D8D8B5B5B5B5B5B5B5B5B5B5B5B5B5B5D8" +
                "B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5" +
                "B5B5B5B5B5B5C9D0BCB5B5B5B5B5B5B5B5B5B5B5B5B5C9D7D7C9B5B5B5B5B5B5" +
                "B5B5B5B5B5B5C9D7D7D0BCB5B5B5B5B5B5B5B5B5B5B5C9D0BCB5B5B5B5B5B5B5" +
                "B5B5B5B5B5B5BCB5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5" +
                "D8B5B5B5B5B5B5B5B5B5B5B5B5B5B5B5D8D8B5B5B5B5B5B5B5B5B5B5B5B5D8D8" +
                "D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8",
            "K" => // Kick
                "D80000000000000000000000000000D800000000000000000000000000000000" +
                "0000306666663C0000366666663000000000306666663C00363C666666300000" +
                "0000306666663C30666666666630000000003066666666666666666666300000" +
                "00003066666666666666666600000000000030666666666666663C3000000000" +
                "000030666666666666663C300000000000003066666666666666666600000000" +
                "000030666666666666666666663000000000306666663C306666666666300000" +
                "0000306666663C003C666666663000000000306666663C000036666666300000" +
                "00000000000000000000000000000000D80000000000000000000000000000D8",
            "TT" => // TikTok
                "D80000000000000E40390000000000D8000000000000000E8FD7AC0000000000" +
                "000000000000000E8FD7D77300000000000000000000000E8FD7D7D032070000" +
                "000000000000000E8FD7D7D7D788000000000000070E000E8FD7D7D7D7D79800" +
                "000007406B8F880E8FD7D09EC9D098000007408FD7D7D7988FD7D04924494900" +
                "000E8FD7D7D7D1988FD7D049000000000040B3D7D7C297988FD7D04900000000" +
                "0040D7D7C97300158FD7D04900000000000ED7D7D02B0746B3D7C94900000000" +
                "000088D7D7AC6B8FD7D7C22400000000000007D0D7D7D7D7D7CABC0000000000" +
                "00000000CAD7D7D0C9BC240000000000D8000000004973976D240000000000D8",
            "FL" => // Fansly
                "D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8" +
                "D8D8D8D83BD8D8D8D8D8D83BD8D8D8D8D8D83B3B3B3B3BD8D83B3B3B3B3BD8D8" +
                "D83B3B3BD83B3B3B3B3B3BD83B3B3BD8D83B3BD8D8D8D83B3B3BD8D8D83B3BD8" +
                "D83B3BD8D8D83B3B3B3BD8D8D83B3BD8D8D83B3BD83B3B3B3B3B3BD83B3BD8D8" +
                "D8D8D83B3B3B3B3BD83B3B3B3BD8D8D8D8D8D8D83B3B3B3B3B3B3B3BD8D8D8D8" +
                "D8D8D8D8D83B3B3B3B3B3BD8D8D8D8D8D8D8D8D8D8D83B3B3B3BD8D8D8D8D8D8" +
                "D8D8D8D8D8D8D83B3BD8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8" +
                "D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8D8",
            _ => null
        };
        return tile == null ? null : StreamTile.Encode16(Array.ConvertAll(Convert.FromHexString(tile), value => (int)value));
    }
}

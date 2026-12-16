using System.Text.RegularExpressions;

namespace ChatAvi;

// All sources deliver on the relay dispatcher. Defer formatting and artwork until
// the post reaches the front of the bounded OSC queue.
internal readonly record struct LivePost(string Channel, string Id, string UserId, DateTimeOffset SentAt,
    Func<ChatMessage> Format, bool Support = false, AlertOutput Output = AlertOutput.Message)
{
    internal long QueuedAt { get; init; }
}

internal sealed record ChatSink(Action<LivePost> Post, Action<ChatRemoval> Remove, Action<string> Status)
{
    // A canceled WebView may still finish a callback after a retry or removal.
    // Guard all three callbacks so stale events cannot change the new session.
    internal ChatSink Until(CancellationToken token) => new(
        item => { if (!token.IsCancellationRequested) Post(item); },
        item => { if (!token.IsCancellationRequested) Remove(item); },
        state => { if (!token.IsCancellationRequested) Status(state); });
}

internal interface IChatSource
{
    Task Listen(ChatSink sink, CancellationToken stop);
}

internal enum ViewerPage { Other, Chat, ResolveVideo }

internal sealed record ChatProvider(string Name, string Tag, string Example, string[] Hosts,
    Func<Uri, string?> FromLink, Func<string, string?> Normalize, Func<string, Uri>? Page = null,
    Func<Uri, Uri, ViewerPage>? Route = null)
{
    internal ViewerPage Match(Uri expected, Uri actual)
    {
        if (!Owns(actual) || actual.IdnHost != expected.IdnHost) return ViewerPage.Other;
        if (Route != null) return Route(expected, actual);
        return expected.AbsolutePath.TrimEnd('/') == actual.AbsolutePath.TrimEnd('/') ? ViewerPage.Chat : ViewerPage.Other;
    }

    public override string ToString() => Name;
    public bool Owns(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        Hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase);
}

internal sealed record ChatTarget(ChatProvider Provider, string Address)
{
    // Keys are persisted and scope moderation. Keep them independent of UI labels.
    public string Key => Provider.Name + ":" + Address;
    public string Label => Provider.Name + " · " + Address;
    public Uri Page => Provider.Page!(Address);
}

internal static class ChatProviders
{
    private static string? Login(string raw, string pattern)
    {
        string login = raw.TrimStart('#', '@').ToLowerInvariant();
        return Regex.IsMatch(login, pattern, RegexOptions.CultureInvariant) ? login : null;
    }

    private static string? Single(Uri uri)
    {
        string path = uri.AbsolutePath.Trim('/');
        return path.Contains('/') ? null : path;
    }

    private static string? TwitchLogin(string input)
    {
        string login = TwitchChat.NormalizeChannel(input);
        return TwitchChat.ValidChannel(login) ? login : null;
    }

    internal static readonly ChatProvider Twitch = new("Twitch", "TW", "Twitch login or stream link",
        ["twitch.tv", "www.twitch.tv", "m.twitch.tv"], Single, TwitchLogin);

    internal static readonly ChatProvider YouTube = new("YouTube", "YT", "Video link, video ID or @handle",
        ["youtu.be", "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com"], VideoFromLink,
        s => VideoId(s) || Regex.IsMatch(s, @"\Achannel/UC[A-Za-z0-9_-]{22}\z") ? s : Regex.IsMatch(s, @"\A@[\p{L}\p{M}\p{N}_.-]{1,60}\z") ? s.ToLowerInvariant() : null,
        s => VideoId(s) ? YouTubeChat(s) : new Uri($"https://www.youtube.com/{s}/live"), MatchYouTube);

    private static ViewerPage MatchYouTube(Uri expected, Uri actual)
    {
        if (expected.AbsolutePath.EndsWith("/live", StringComparison.Ordinal))
            return actual.AbsolutePath == "/watch" || actual.AbsolutePath.TrimEnd('/') == expected.AbsolutePath
                ? ViewerPage.ResolveVideo : ViewerPage.Other;
        return actual.AbsolutePath == "/live_chat" && VideoFromLink(actual) == VideoFromLink(expected)
            ? ViewerPage.Chat : ViewerPage.Other;
    }

    internal static readonly ChatProvider Kick = new("Kick", "K", "Kick login or stream link",
        ["kick.com", "www.kick.com"], uri => uri.AbsolutePath.Trim('/').Split('/') is ["popout", var channel, "chat"] ? channel : Single(uri),
        s => Login(s, @"\A[a-z0-9_-]{1,40}\z"), s => new Uri($"https://kick.com/popout/{s}/chat"));

    internal static readonly ChatProvider TikTok = new("TikTok", "TT", "TikTok @handle or LIVE link",
        ["tiktok.com", "www.tiktok.com", "m.tiktok.com"],
        uri => HandleFromPath(uri.AbsolutePath.Trim('/').Split('/')),
        s => Login(s, @"\A[a-z0-9_][a-z0-9_.]{0,23}\z") is string name && !name.EndsWith('.') ? "@" + name : null,
        s => new Uri($"https://www.tiktok.com/{s}/live"));

    internal static readonly ChatProvider Fansly = new("Fansly", "FL", "Creator or chat link",
        ["fansly.com", "www.fansly.com"], FanslyFromLink, FanslyAddress,
        address => new Uri("https://fansly.com/" + (address.StartsWith("chatroom/") ? address : "live/" + address)),
        (expected, actual) => string.Equals(expected.AbsolutePath, actual.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            ? ViewerPage.Chat : ViewerPage.Other);

    private static string? FanslyFromLink(Uri uri) => uri.AbsolutePath.Trim('/').Split('/') switch
    {
        ["live", var creator] => creator,
        ["chatroom", var id] => "chatroom/" + id,
        [var creator] => creator,
        _ => null
    };

    private static string? FanslyAddress(string raw)
    {
        if (Regex.IsMatch(raw, @"\Achatroom/[1-9][0-9]{0,19}\z")) return raw;
        var creator = Login(raw, @"\A[a-z0-9_][a-z0-9_.-]{0,63}\z");
        return creator is "live" or "broadcast" or "chatroom" or "messages" or "creator" or "settings"
            or "home" or "login" or "post" or "explore" or "notifications" or "subscriptions" ? null : creator;
    }

    internal static readonly ChatProvider[] All = [Twitch, YouTube, Kick, TikTok, Fansly];

    internal static bool VideoId(string id) => Regex.IsMatch(id, @"\A[A-Za-z0-9_-]{11}\z");
    internal static Uri YouTubeChat(string id) => new($"https://www.youtube.com/live_chat?is_popout=1&v={id}");

    private static string? HandleFromPath(string[] parts) =>
        parts is [_] or [_, "live"] && parts[0].StartsWith('@') ? parts[0] : null;

    private static string? VideoFromLink(Uri uri)
    {
        string[] path = Uri.UnescapeDataString(uri.AbsolutePath).Trim('/').Split('/');
        if (uri.IdnHost == "youtu.be") return path.Length == 1 ? path[0] : null;
        if (path is ["watch" or "live_chat"])
            return uri.Query.TrimStart('?').Split('&').FirstOrDefault(v => v.StartsWith("v=", StringComparison.Ordinal))?[2..];
        if (path is ["live" or "shorts" or "embed", var video]) return video;
        if (path is ["channel", _] or ["channel", _, "live"]) return "channel/" + path[1];
        return HandleFromPath(path);
    }

    // Only canonical provider addresses are persisted. Tracking tokens and arbitrary URLs never enter the viewer.
    internal static ChatTarget? Parse(string? input, ChatProvider? selected = null)
    {
        string raw = input?.Trim() ?? "";
        if (raw.Length is 0 or > 2048) return null;
        var provider = selected ?? Twitch;
        if (raw.Contains('/') || raw.Contains(':'))
        {
            if (!Uri.TryCreate(raw.Contains("://") ? raw : "https://" + raw, UriKind.Absolute, out var uri)) return null;
            var match = All.FirstOrDefault(p => p.Owns(uri));
            if (match?.FromLink(uri) is not string value) return null;
            provider = match;
            raw = value;
        }
        return provider.Normalize(raw) is string name ? new(provider, name) : null;
    }

    internal static ChatTarget? Restore(string? key)
    {
        if (key?.Split(':', 2) is not [var name, var address]) return null;
        var provider = All.FirstOrDefault(p => p.Name == name && p.Page != null);
        return provider?.Normalize(address) is string value ? new(provider, value) : null;
    }
}

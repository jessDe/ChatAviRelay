using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ChatAvi;

// A provider reader returns only chat rows, never raw page HTML or credentials.
internal sealed record ViewerPart(string? Text, string? Image = null, string? Art = null);
internal sealed record ViewerRow(string? Id, string? Name, ViewerPart[]? Parts, string? Color = null,
    string? User = null, bool Deleted = false, bool Highlight = false, bool Verified = false);
internal sealed record ViewerMedia(string Id, byte[][] Frames);
internal sealed record ViewerBatch(string? State, ViewerRow[]? Rows, string? Video = null, ViewerMedia[]? Media = null);

internal static class ViewerReader
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Script(ChatProvider provider, string streamArt = "true")
    {
        string reader = RelayResources.ReadText("Sources.Reader.js");
        string platform = RelayResources.ReadText($"Sources.{provider.Name}.js");
        if (provider == ChatProviders.Fansly)
            platform = platform.Replace("/*FANSLY_ART*/ null", RelayResources.ReadText("Sources.FanslyArtwork.js"));
        return $"({reader})({platform},{streamArt})";
    }

    // Page scripts can supply image URLs. Check the host before the relay
    // downloads anything outside the platform's browser session.
    internal static string? Image(string? url)
    {
        if (url is not { Length: > 0 and <= 2048 } || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return null;
        string host = uri.IdnHost;
        return host is "files.kick.com" or "images.kick.com" or "yt3.ggpht.com" or "www.youtube.com" or "cdn.7tv.app"
            || host.EndsWith(".googleusercontent.com", StringComparison.Ordinal)
            || host.EndsWith(".ytimg.com", StringComparison.Ordinal)
            || host.EndsWith(".tiktokcdn.com", StringComparison.Ordinal)
            || host.EndsWith(".tiktokcdn-us.com", StringComparison.Ordinal)
            || host.EndsWith(".tiktokcdn-eu.com", StringComparison.Ordinal)
            ? uri.AbsoluteUri : null;
    }
}

internal sealed class ViewerFeed(ChatTarget target, ChatBotFilter bots, Func<string, string?> image,
    Action<ChatMessage, Func<ChatMessage>> remember, Func<bool> showRoom,
    StreamedEmotes? stream = null, Action? artworkChanged = null)
{
    private readonly Dictionary<string, EmoteSource[]> _media = new();
    private readonly Queue<string> _mediaOrder = new();
    internal bool StreamArt => stream != null && stream.Mode != EmoteStreaming.Off;

    // Samples can arrive several polls after the message. Keep the lookup
    // room-local and bounded regardless of how long the stream has been open.
    internal void DeliverMedia(ViewerMedia[]? samples)
    {
        if (!StreamArt || target.Provider != ChatProviders.Fansly || samples is not {Length: 1 or 2}) return;
        foreach (var sample in samples)
        {
            if (sample?.Id is not { Length: > 0 and <= 100 } || sample.Frames is not {Length: >= 1 and <= 3} ||
                sample.Frames.Any(frame => frame is not { Length: 64 * 64 * 4 })) continue;
            if (_media.ContainsKey(sample.Id)) continue;
            if (_media.Count >= 32) _media.Remove(_mediaOrder.Dequeue());
            _mediaOrder.Enqueue(sample.Id);
            _media[sample.Id] = sample.Frames.Select(EmoteSource.FromFrame).ToArray();
            artworkChanged?.Invoke();
        }
    }

    // Web pages can recycle chat nodes or replay the last batch on reconnect.
    // Keep a bounded set of IDs for this room, including deletion markers.
    private const int RecentIdLimit = 2048;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _recent = new();

    internal void Deliver(ViewerRow row, ChatSink sink)
    {
        if (row.Id is not { Length: > 0 and <= 256 }) return;
        var id = target.Key + "/" + row.Id;
        bool fresh = _seen.Add(id);
        if (fresh)
        {
            _recent.Enqueue(id);
            if (_recent.Count > RecentIdLimit) _seen.Remove(_recent.Dequeue());
        }
        // Deletions normally refer to an ID we have already seen.
        if (row.Deleted)
        {
            sink.Remove(ChatRemoval.Message(id, target.Key));
            return;
        }
        if (!fresh || string.IsNullOrWhiteSpace(row.Name) || row.Parts is not { Length: > 0 and <= 128 } ||
            bots.Ignores(row.Name) || bots.Ignores(row.User)) return;
        // Inline markup can split a single word into several text nodes.
        if (bots.BlocksMessage(string.Concat(row.Parts.Select(part => part?.Text)))) return;
        string name = ChatArtwork.Literal(row.Name.Trim());
        if (name.Length > 40) name = name[..40];
        var sent = DateTimeOffset.UtcNow;
        string user = target.Key + "/" + (row.User ?? name);
        string room = showRoom() ? target.Address : "";
        string color = row.Color is { Length: 7 } && Regex.IsMatch(row.Color, "^#[0-9a-fA-F]{6}$") ? row.Color :
            target.Provider.Tag switch { "YT" => "#FF7575", "K" => "#70EF53", "FL" => "#41BCFF", _ => "#4AE5E9" };

        // Capture the sender and room now. Defer image lookups until the post
        // reaches the queue head, then retry only posts containing images.
        bool verified = target.Provider == ChatProviders.Fansly && row.Verified;
        ChatMessage Format()
        {
            var body = new StringBuilder();
            foreach (var part in row.Parts)
            {
                if (part == null) continue;
                string? icon = part.Art != null && _media.TryGetValue(part.Art, out var frames)
                    ? stream?.FanslyArt(frames)
                    : ViewerReader.Image(part.Image) is string url ? image(url) : null;
                body.Append(icon ?? ChatArtwork.Literal(part.Text ?? ""));
                if (body.Length >= 1000) break;
            }
            var badge = verified && StreamArt ? stream!.FanslyVerified() : null;
            var post = new ChatMessage(name, body.ToString().Trim(), color, badge ?? "", id, user, sent,
                row.Highlight ? ChatEffect.Highlight : ChatEffect.None)
            { Channel = target.Key };
            post.SetSourceLabel(target.Provider.Name, room);
            return post;
        }
        ChatMessage First()
        {
            var post = Format();
            if (verified || row.Parts.Any(p => p?.Image != null || p?.Art != null)) remember(post, Format);
            return post;
        }
        sink.Post(new(target.Key, id, user, sent, First, row.Highlight));
    }
}

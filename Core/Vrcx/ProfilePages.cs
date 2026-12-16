using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ChatAvi;

// Per-connection cache. Slow sites must never stall discovery or keep a departed player in chat.
internal sealed class ProfilePages(HttpClient? client = null)
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 1024 * 1024
    };
    private static readonly Regex Allowed = new(
        @"\A(?:(?:linktr\.ee|beacons\.ai|bio\.link|solo\.to|allmylinks\.com)/[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,63}|[a-z0-9][a-z0-9-]{0,61}[a-z0-9]\.carrd\.co)\z",
        RegexOptions.NonBacktracking);
    private static readonly Regex TwitchLink = new(
        @"\A(?:https?:)?//(?:(?:www|m)\.)?twitch\.tv/([a-z0-9_]{1,25})/?(?:[?#].*)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "directory", "downloads", "jobs", "login", "p", "popout", "search", "settings", "signup",
        "store", "subscriptions", "turbo", "videos", "wallet"
    };

    private sealed record Page(string[] Channels, bool Available = true);
    private sealed record Lookup(Task<Page> Result, long Started);
    private readonly Dictionary<string, Lookup> pages = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, string[]> Resolved = new(StringComparer.Ordinal);
    internal string Status { get; private set; } = "";

    internal void IncludeChannels(string[]? addresses, HashSet<string> channels, long now, CancellationToken stop)
    {
        Status = "";
        Resolved.Clear();
        if (addresses == null || addresses.Length == 0) return;
        var current = addresses.Where(page => page is { Length: <= 90 } && Allowed.IsMatch(page))
            .Take(256).ToHashSet(StringComparer.Ordinal);
        foreach (var old in pages.Where(p => !current.Contains(p.Key) && p.Value.Result.IsCompleted)
                     .OrderBy(p => p.Value.Started).Take(Math.Max(0, pages.Count + current.Count - 512)).ToArray())
            pages.Remove(old.Key);

        int slots = 3 - pages.Values.Count(p => !p.Result.IsCompleted);
        int checkedPages = 0, matched = 0, unavailable = 0;
        foreach (string page in current)
        {
            if (!pages.TryGetValue(page, out var item) || item.Result.IsCanceled ||
                (item.Result.IsCompletedSuccessfully && !item.Result.Result.Available && now - item.Started >= 300_000))
            {
                if (slots <= 0) continue;
                slots--;
                item = pages[page] = new(Fetch(page, stop), now);
            }
            if (!item.Result.IsCompletedSuccessfully) continue;
            checkedPages++;
            if (!item.Result.Result.Available) unavailable++;
            if (item.Result.Result.Channels is { Length: > 0 } found)
            {
                channels.UnionWith(found);
                Resolved[page] = found;
                matched++;
            }
        }
        if (current.Count > 0) Status = $"\n{checkedPages}/{current.Count} profile pages checked · {matched} with channel links"
            + (unavailable > 0 ? $" · {unavailable} unavailable" : "");
    }

    private async Task<Page> Fetch(string page, CancellationToken stop)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + page);
            request.Headers.UserAgent.ParseAdd("ChatAviRelay/1.0");
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await (client ?? Http).SendAsync(request, stop).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK ||
                response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml")) return new([], false);
            string html = await response.Content.ReadAsStringAsync(stop).ConfigureAwait(false);
            return new(ParseChannels(html));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception) { return new([], false); } // A single unavailable or malformed page must not interrupt chat.
    }

    internal static string? Parse(string html) => ParseChannels(html).FirstOrDefault(LobbyChannel.IsTwitch);

    internal static string[] ParseChannels(string html)
    {
        var doc = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
        doc.LoadHtml(html);
        var social = new HashSet<string>(StringComparer.Ordinal);
        var links = new HashSet<string>(StringComparer.Ordinal);
        static void Add(string? url, HashSet<string> output)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            var match = TwitchLink.Match(url.Trim());
            if (!match.Success)
            {
                string link = url.Trim();
                if (link.StartsWith("//")) link = "https:" + link;
                if (!link.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || link.Contains('\\')) return;
                if (ChatProviders.Parse(link) is { } target && target.Provider != ChatProviders.Twitch
                    && LobbyChannel.Viewer(target.Key) != null) output.Add(target.Key);
                return;
            }
            string login = match.Groups[1].Value.ToLowerInvariant();
            if (TwitchChat.ValidChannel(login) && !Reserved.Contains(login)) output.Add(login);
        }
        foreach (var anchor in doc.DocumentNode.Descendants("a"))
        {
            string href = WebUtility.HtmlDecode(anchor.GetAttributeValue("href", ""));
            Add(href, links);
            if (anchor.GetAttributeValue("rel", "").Split(' ').Contains("me")) Add(href, social);
        }
        // Linktree also exposes the owner's social icons in structured profile metadata.
        foreach (var script in doc.DocumentNode.Descendants("script"))
        {
            if (script.GetAttributeValue("type", "") != "application/ld+json") continue;
            try
            {
                using var json = JsonDocument.Parse(script.InnerText);
                ReadSocial(json.RootElement);
            }
            catch (JsonException) { }
        }
        void ReadSocial(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) ReadSocial(item);
                return;
            }
            if (element.ValueKind != JsonValueKind.Object) return;
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name is "mainEntity" or "@graph" or "about") ReadSocial(property.Value);
                if (property.Name != "sameAs") continue;
                if (property.Value.ValueKind == JsonValueKind.String) Add(property.Value.GetString(), social);
                if (property.Value.ValueKind == JsonValueKind.Array)
                    foreach (var value in property.Value.EnumerateArray())
                        if (value.ValueKind == JsonValueKind.String) Add(value.GetString(), social);
            }
        }
        // An ambiguous pair of promotions on one site must not hide a
        // clear owner link on another platform.
        return social.Concat(links).GroupBy(LobbyChannel.Platform)
            .Select(group => group.Any(social.Contains) ? group.Where(social.Contains) : group)
            .Select(group => group.Distinct().ToArray())
            .Where(group => group.Length == 1).Select(group => group[0]).ToArray();
    }
}

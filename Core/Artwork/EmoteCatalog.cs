using System.Net;
using System.Text.Json.Nodes;

namespace ChatAvi;

/// <summary>Resolves channel aliases before global aliases and keeps old data during provider outages.</summary>
internal sealed class EmoteCatalog(HttpClient http, Action changed) : IDisposable
{
    private const int RefreshMs = 10 * 60 * 1000;
    private readonly Dictionary<string, (long Time, Dictionary<string, EmoteSource> Words)> catalogs = new();
    private readonly CancellationTokenSource stop = new();

    internal EmoteSource? Lookup(string room, string word)
    {
        if (catalogs.TryGetValue(room, out var local) && local.Words.TryGetValue(word, out var source))
            return source;
        return catalogs.TryGetValue("global", out var global) ? global.Words.GetValueOrDefault(word) : null;
    }

    internal void ObserveRoom(string login, string? id)
    {
        if (id is not { Length: > 0 and <= 24 } || !id.All(char.IsAsciiDigit) || !TwitchChat.ValidChannel(login)) return;
        Observe("global", null);
        Observe(login, id);
    }

    private void Observe(string scope, string? id)
    {
        long now = Environment.TickCount64;
        if (catalogs.TryGetValue(scope, out var old) && now - old.Time < RefreshMs) return;
        if (catalogs.Count >= TwitchChat.MaxChatRooms + 1 && !catalogs.ContainsKey(scope))
            catalogs.Remove(catalogs.Where(k => k.Key != "global").MinBy(k => k.Value.Time).Key);
        catalogs[scope] = (now, old.Words ?? new(StringComparer.Ordinal));
        _ = LoadCatalog(scope, id, now, stop.Token);
    }

    private async Task LoadCatalog(string scope, string? id, long stamp, CancellationToken token)
    {
        string[] providers = ["7tv", "bttv", "ffz"];
        var lists = await Task.WhenAll(providers.Select(p => Provider(p, id, token)));
        if (token.IsCancellationRequested || !catalogs.TryGetValue(scope, out var prior) || prior.Time != stamp) return;
        var words = new Dictionary<string, EmoteSource>(StringComparer.Ordinal);
        for (int i = 0; i < providers.Length; i++)
        {
            // Keep the last known aliases for a temporarily unavailable provider.
            var aliases = lists[i]?.AsEnumerable() ?? prior.Words.Where(kv => kv.Value.Provider == providers[i]);
            foreach (var kv in aliases) words.TryAdd(kv.Key, kv.Value);
        }
        catalogs[scope] = (stamp, words);
        changed();
    }

    private async Task<Dictionary<string, EmoteSource>?> Provider(string provider, string? room, CancellationToken token)
    {
        var result = new Dictionary<string, EmoteSource>(StringComparer.Ordinal);
        string url = provider switch
        {
            "7tv" => "https://7tv.io/v3/" + (room == null ? "emote-sets/global" : "users/twitch/" + room),
            "bttv" => "https://api.betterttv.net/3/cached/" + (room == null ? "emotes/global" : "users/twitch/" + room),
            _ => "https://api.frankerfacez.com/v1/" + (room == null ? "set/global" : "room/id/" + room)
        };
        try
        {
            var data = JsonNode.Parse(await http.GetByteArrayAsync(url, token));
            IEnumerable<JsonNode?> items = provider switch
            {
                "7tv" => ((room == null ? data : data?["emote_set"])?["emotes"] as JsonArray) ?? new(),
                "bttv" when room == null => data as JsonArray ?? new(),
                "bttv" => (data?["channelEmotes"] as JsonArray ?? new()).Concat(data?["sharedEmotes"] as JsonArray ?? new()),
                _ => (data?["sets"] as JsonObject ?? new()).SelectMany(p => p.Value?["emoticons"] as JsonArray ?? new())
            };
            foreach (var item in items)
            {
                string? code = item?[provider == "bttv" ? "code" : "name"]?.ToString(), id = item?["id"]?.ToString();
                if (string.IsNullOrEmpty(code) || !EmoteSource.ValidId(id)) continue;
                string path = provider switch
                {
                    "7tv" => $"https://cdn.7tv.app/emote/{id}/2x." + (item?["data"]?["animated"]?.GetValue<bool>() == true ? "gif" : "png"),
                    "bttv" => $"https://cdn.betterttv.net/emote/{id}/2x",
                    _ => $"https://cdn.frankerfacez.com/emote/{id}/" + (item?["urls"]?["2"] != null ? "2" : "1")
                };
                string? large = provider switch
                {
                    "7tv" => path.Replace("/2x", "/4x"),
                    "bttv" => path.Replace("/2x", "/3x"),
                    _ => item?["urls"]?["4"] != null ? $"https://cdn.frankerfacez.com/emote/{id}/4" : null
                };
                result.TryAdd(code, new(provider, id!, path, provider == "ffz" ? null : path.Replace("/2x", "/1x"), large));
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return result; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
        return result;
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}

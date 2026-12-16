using System.Drawing;
using System.Net;
using System.Security.Cryptography;

namespace ChatAvi;

internal sealed partial class StreamedEmotes : IDisposable
{
    internal const int ChunkSize = 24, Chunks = StreamTile.Length / ChunkSize, FirstCommand = 23;
    internal sealed record Packet(int Bank, int Generation, int Chunk, byte[] Data)
    {
        internal int Offset => ((Data.Length == HighQualityTile.Length ? Bank % ChatArtwork.StreamPageSize * Chunks : 0) + Chunk) * ChunkSize;
        // The extra page uses the previously idle command. Its selector identifies
        // both the bank and the chunk, so consecutive extra writes can be latched.
        private int ExtraIndex => (Bank - ChatArtwork.StreamPageSize) * Chunks + Chunk;
        internal int Command => Bank < ChatArtwork.StreamPageSize ? FirstCommand + Chunk : 31;
        internal int Selector => Bank < ChatArtwork.StreamPageSize ? 32 + 64 * Bank : 10 + 10 * ExtraIndex;
        internal int DispatchKey => Bank < ChatArtwork.StreamPageSize ? Command : 32 + ExtraIndex;
    }

    private sealed class Entry(EmoteSource source, int bank, int banks, int generation)
    {
        internal readonly EmoteSource Source = source;
        internal Entry? Parent;
        internal readonly int Bank = bank, Banks = banks;
        internal bool IsPlatform => Source.IsPlatform;
        internal bool IsChannel => Source.IsIcon;
        internal readonly int Generation = generation;
        internal CancellationTokenSource? Download;
        internal byte[]? Pixels;
        internal Bitmap? Image;
        internal int Sent, Repair, ReplayLeft;
        internal int Parts => Pixels == null ? 0 : Pixels.Length / ChunkSize;
        internal bool Ready => Pixels != null && Sent >= Parts;
        internal long Used = Environment.TickCount64;
    }

    private static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 12 * 1024 * 1024
    };
    private readonly Entry?[] entries = new Entry?[ChatArtwork.StreamSlots];
    private const int GenerationsPerPage = 127;
    private readonly int[] generations = Enumerable.Range(0, ChatArtwork.StreamSlots)
        .Select(bank => bank / ChatArtwork.StreamPageSize * GenerationsPerPage + RandomNumberGenerator.GetInt32(1, GenerationsPerPage + 1)).ToArray();
    private EmoteCatalog catalog;
    private readonly Dictionary<string, long> retry = new();
    private readonly EmoteLoader loader;
    private readonly Func<int, bool> pinned;
    private readonly Action changed;
    private int channelCursor, emoteCursor, channelRepairs;
    private bool disposed, waitingForChannel, waitingForEmote;
    internal EmoteStreaming Mode { get; private set; } = EmoteStreaming.Standard;

    internal StreamedEmotes(string directory, Func<int, bool> pinned, Action changed)
    {
        loader = new EmoteLoader(Http, directory);
        catalog = new EmoteCatalog(Http, changed);
        this.pinned = pinned;
        this.changed = changed;
    }

    internal void SetMode(EmoteStreaming mode)
    {
        if (Mode == mode) return;
        Mode = mode;
        catalog.Dispose();
        catalog = new EmoteCatalog(Http, changed);
        foreach (var e in entries)
            if (e is { IsChannel: false }) Remove(e);
        waitingForEmote = false;
        retry.Clear();
        emoteCursor = 0;
        changed();
    }

    internal string? Twitch(string id)
    {
        if (Mode == EmoteStreaming.Off || !EmoteSource.ValidId(id)) return null;
        string prefix = $"https://static-cdn.jtvnw.net/emoticons/v2/{id}/static/dark/";
        return Find(new("twitch", id, prefix + "2.0", prefix + "1.0", prefix + "3.0"));
    }

    internal string? ViewerEmote(string url) => Find(new("viewer", url, url));

    internal string? PlatformIcon(ChatProvider provider) => Find(new("platform", provider.Tag, "platform:" + provider.Tag));

    internal string? ChannelIcon(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var image) || image.Scheme != Uri.UriSchemeHttps)
            return null;
        // Twitch changes the image URL when a broadcaster changes their profile picture.
        return Find(new("channel", image.AbsoluteUri, image.AbsoluteUri));
    }

    internal string? Word(string room, string word) =>
        Mode != EmoteStreaming.Off && catalog.Lookup(room, word) is { } source ? Find(source) : null;

    internal void ObserveRoom(string login, string? id)
    {
        if (!disposed && Mode != EmoteStreaming.Off) catalog.ObserveRoom(login, id);
    }

    private static int Slot(int bank, int generation) => ChatArtwork.StreamBase + bank % ChatArtwork.StreamPageSize * ChatArtwork.Radix + generation;
    private int BanksPerEmote => Mode == EmoteStreaming.HighQuality ? ChatArtwork.StreamPageSize : 1;

    private int EvictionCost(Entry e, bool forChannel, long now)
    {
        // Any primary image can reclaim a spare animation frame.
        if (e.Parent != null) return 1;
        if (e.IsPlatform && !pinned(Slot(e.Bank, e.Generation)) && now - e.Used > 2000) return 1;
        bool canPreempt = forChannel && !e.IsChannel;
        if (!e.Ready) return canPreempt ? 2 : int.MaxValue;
        bool aged = now - e.Used > 2000;
        if (!aged && !canPreempt) return int.MaxValue;
        if (pinned(Slot(e.Bank, e.Generation))) return canPreempt ? 3 : int.MaxValue;
        return aged ? 1 : 2;
    }

    // HQ images occupy one aligned page. A channel portrait always occupies a single bank.
    private int AvailableBank(bool channel, bool small = false, bool spareOnly = false)
    {
        int width = channel || small ? 1 : BanksPerEmote;
        int best = -1, bestCost = int.MaxValue;
        long oldest = long.MaxValue, now = Environment.TickCount64;
        // Pack small portraits together when possible so the other page can still fit an HQ emote.
        int firstIcon = channel ? Array.FindIndex(entries, e => e is { IsChannel: true }) : -1;
        int start = firstIcon < 0 ? 0 : firstIcon - firstIcon % ChatArtwork.StreamPageSize;
        for (int offset = 0; offset < entries.Length; offset += width)
        {
            int i = (start + offset) % entries.Length;
            int cost = 0;
            long lastUsed = 0;
            for (int j = i; j < i + width; j++)
            {
                var e = entries[j];
                if (e == null) continue;
                // In a long session every bank eventually has cached pixels.
                // Allow spare frames to reuse stale, offscreen cache entries.
                if (spareOnly && (now - e.Used <= 2000 || IsVisible(e))) { cost = int.MaxValue; break; }
                cost = Math.Max(cost, EvictionCost(e, channel, now));
                if (cost == int.MaxValue) break;
                lastUsed = Math.Max(lastUsed, e.Used);
                j = e.Bank + e.Banks - 1;
            }
            if (cost == 0) return i;
            if (cost < bestCost || (cost == bestCost && cost != int.MaxValue && lastUsed < oldest))
            {
                best = i;
                bestCost = cost;
                oldest = lastUsed;
            }
        }
        return best;
    }

    private void Remove(Entry e)
    {
        Array.Clear(entries, e.Bank, e.Banks);
        if (e.Parent == null && e.Source.Frame != null)
            foreach (var child in entries)
                if (child?.Parent == e) Remove(child);
        e.Download?.Cancel();
        e.Image?.Dispose();
    }

    private string? Find(EmoteSource source, Entry? parent = null)
    {
        bool channel = source.IsIcon;
        if (disposed || (!channel && Mode == EmoteStreaming.Off)) return null;
        int bank = Array.FindIndex(entries, e => e != null && e.Parent == parent &&
            (source.Frame != null ? e.Source.Url == source.Url : e.Source == source));
        if (bank >= 0)
        {
            var e = entries[bank]!;
            e.Used = Environment.TickCount64;
            return e.Ready || e.IsPlatform ? char.ConvertFromUtf32(ChatArtwork.SymbolBase + Slot(bank, e.Generation)) : null;
        }
        if (retry.TryGetValue(source.Url, out long until) && Environment.TickCount64 < until) return null;
        bool small = source.Provider == "verified";
        bank = AvailableBank(channel, small, parent != null);
        if (bank < 0)
        {
            if (parent != null) return null;
            if (channel) waitingForChannel = true; else waitingForEmote = true;
            return null;
        }
        var mark = source.IsPlatform ? PlatformIcons.Pixels(source.Id) : null;
        if (source.IsPlatform && mark == null) return null;
        int banks = channel || small ? 1 : BanksPerEmote;
        bool displaced = false;
        for (int i = bank; i < bank + banks; i++)
            if (entries[i] is { } victim) { displaced |= victim.Ready; Remove(victim); }
        int pageBase = bank / ChatArtwork.StreamPageSize * GenerationsPerPage;
        int generation = generations[bank];
        do { generation = pageBase + (generation - pageBase) % GenerationsPerPage + 1; }
        while (Array.IndexOf(generations, generation, bank, banks) >= 0);
        Array.Fill(generations, generation, bank, banks);
        var entry = new Entry(source, bank, banks, generation) { Parent = parent };
        Array.Fill(entries, entry, bank, banks);
        if (mark != null)
        {
            // Reserve the final two glyph cells immediately. The avatar checks all
            // six chunk generations before rendering, and preview has the image now.
            entry.Image = StreamTile.Preview(mark);
            entry.Pixels = mark;
        }
        else _ = Load(bank, entry);
        if (displaced) changed();
        return mark != null ? char.ConvertFromUtf32(ChatArtwork.SymbolBase + Slot(bank, generation)) : null;
    }

    internal Bitmap? ImageAt(int slot)
    {
        if (!ChatArtwork.IsStream(slot)) return null;
        int index = slot - ChatArtwork.StreamBase;
        int generation = index % ChatArtwork.Radix;
        int bank = index / ChatArtwork.Radix + (generation > GenerationsPerPage ? ChatArtwork.StreamPageSize : 0);
        var e = entries[bank];
        return e?.Bank == bank && e.Generation == generation ? e.Image : null;
    }

    internal bool Pending => entries.Any(e => e?.Pixels != null &&
        ((!e.Ready && !e.IsPlatform) || ((!e.Ready || e.ReplayLeft > 0) && pinned(Slot(e.Bank, e.Generation)))));

    internal void ReplayVisible()
    {
        // Keep completed images ready so glyphs and preview never revert to
        // text. A partly uploaded image needs its earlier chunks sent again.
        foreach (var e in entries)
        {
            if (e?.Pixels == null || !IsVisible(e)) continue;
            if (!e.Ready) e.Sent = 0;
            else
            {
                e.Repair = 0;
                e.ReplayLeft = e.Parts;
            }
        }
    }

    internal Packet? NextPlatform()
    {
        foreach (var e in entries)
            if (e is { IsPlatform: true, Pixels: not null } && (!e.Ready || e.ReplayLeft > 0) && pinned(Slot(e.Bank, e.Generation)))
                return new(e.Bank, e.Generation, e.Ready ? e.Repair : e.Sent, e.Pixels);
        return null;
    }

    internal bool TakeSlotRetry()
    {
        bool channel = waitingForChannel && AvailableBank(true) >= 0;
        bool emote = waitingForEmote && AvailableBank(false) >= 0;
        if (channel) waitingForChannel = false;
        if (emote) waitingForEmote = false;
        return channel || emote;
    }

    internal Packet? Next(bool repair)
    {
        // New portraits preempt emote uploads. During idle repairs give portraits
        // two turns per emote turn so late viewers can still recover both.
        bool channelFirst = !repair || channelRepairs < 2;
        return NextOfKind(channelFirst, repair) ?? NextOfKind(!channelFirst, repair);
    }

    private Packet? NextOfKind(bool channel, bool repair)
    {
        int cursor = channel ? channelCursor : emoteCursor;
        for (int n = 0; n < entries.Length; n++)
        {
            int i = (n + cursor) % entries.Length;
            var e = entries[i];
            if (e?.Pixels == null || e.Bank != i || e.IsChannel != channel) continue;
            bool fresh = !e.Ready;
            if (fresh && e.IsPlatform && !pinned(Slot(i, e.Generation))) continue;
            if (!fresh && ((!repair && e.ReplayLeft == 0) || !IsVisible(e))) continue;
            int chunk = fresh ? e.Sent : e.Repair;
            return new(i + chunk / Chunks, e.Generation, chunk % Chunks, e.Pixels);
        }
        return null;
    }

    internal void Sent(Packet packet)
    {
        int owner = packet.Data.Length == HighQualityTile.Length ? packet.Bank - packet.Bank % ChatArtwork.StreamPageSize : packet.Bank;
        var e = entries[owner];
        if (e?.Pixels != packet.Data || e.Generation != packet.Generation) return;
        if (e.IsChannel) channelCursor = (owner + 1) % entries.Length;
        else emoteCursor = (owner + 1) % entries.Length;
        if (!e.Ready) { if (++e.Sent == e.Parts) changed(); }
        else
        {
            e.Repair = (e.Repair + 1) % e.Parts;
            if (e.ReplayLeft > 0) e.ReplayLeft--;
            channelRepairs = e.IsChannel ? Math.Min(2, channelRepairs + 1) : 0;
        }
    }

    private async Task Load(int bank, Entry e)
    {
        using var download = new CancellationTokenSource();
        e.Download = download;
        try
        {
            var token = download.Token;
            bool high = e.Banks == ChatArtwork.StreamPageSize;
            byte[] data = await Task.Run(() => loader.ReadPixels(e.Source, high, token), token);
            if (disposed || entries[bank] != e) return;
            e.Image = high ? HighQualityTile.Preview(data) : StreamTile.Preview(data);
            e.Pixels = data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException or InvalidDataException)
        {
            if (disposed || entries[bank] != e) return;
            Array.Clear(entries, bank, e.Banks);
            if (retry.Count > 512) retry.Clear();
            retry[e.Source.Url] = Environment.TickCount64 + 60_000;
        }
        finally { e.Download = null; }
        if (!disposed) changed();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        catalog.Dispose();
        foreach (var e in entries)
            if (e != null) Remove(e);
    }
}

namespace ChatAvi;

internal sealed record LobbyOptions(bool Enabled = false, bool Join = true, bool Leave = true,
    bool Offline = true, int Limit = 10, int Seconds = 60, bool CheckPages = true, bool CheckNotes = true,
    bool Sidebar = true);

// One instance per Connect, including periods with no open chat rooms.
internal sealed class LobbyDiscovery(LobbyOptions options, HttpClient? pageClient = null,
    ChatModules? modules = null, Func<ChatTarget, CancellationToken, Task<bool?>>? probe = null)
{
    private readonly ChatModules enabled = modules ?? new();
    private readonly Dictionary<string, Task<bool?>> checking = new();
    private bool Enabled(string key) => LobbyChannel.Platform(key) is { } provider && enabled.IsEnabled(provider);
    private readonly ProfilePages pages = new(pageClient);
    internal bool CheckNotes => options.CheckNotes;
    internal bool Sidebar => options.Sidebar;
    internal readonly HashSet<string> Automatic = new(StringComparer.Ordinal);
    private readonly HashSet<string> suspended = new(StringComparer.Ordinal);
    internal int WorldVersion { get; private set; }
    internal bool Loading { get; private set; }

    // Keep auto-joined rooms and manual exclusions across live preference edits.
    internal void ApplyOptions(LobbyOptions next)
    {
        if (next == options) return;
        if (next.Seconds != options.Seconds)
        {
            long delta = (next.Seconds - options.Seconds) * 1000L;
            foreach (var (key, stream) in streams.ToArray())
                streams[key] = (stream.Live, stream.Due + delta);
        }
        options = next;
        if (!options.Leave)
        {
            Loading = false;
            suspended.Clear();
        }
        // Ignore an in-flight snapshot taken with the previous privacy filters.
        WorldVersion++;
    }

    internal string[] WorldChanged(bool loading)
    {
        if (!options.Leave) return [];
        WorldVersion++;
        Loading = loading;
        suspended.UnionWith(Automatic);
        return Automatic.ToArray();
    }

    internal void ConfirmWorld(int version)
    {
        if (!Loading && version == WorldVersion) suspended.ExceptWith(present);
    }

    internal bool Paused(string key) => options.Leave && Automatic.Contains(key) && (Loading || suspended.Contains(key));
    internal void Suspend(string key) => suspended.Add(key);
    private readonly HashSet<string> ignored = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> retryJoin = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (bool? Live, long Due)> streams = new(StringComparer.Ordinal);
    private HashSet<string> present = [];
    private long lastSnapshot, retryAfter;
    private string status = "Waiting for VRCX…";
    internal IEnumerable<string> ViewerLinks => present.Where(key => !LobbyChannel.IsTwitch(key));
    internal bool? State(string key) => streams.GetValueOrDefault(key).Live;
    internal string Status => status + (Automatic.Count == 0 ? "" : "\nAuto-joined  " + string.Join(", ", Automatic.Select(LobbyChannel.Label)))
        + (retryJoin.Count == 0 ? "" : "\nRetrying later  #" + string.Join(", #", retryJoin.Keys));

    internal IEnumerable<string> Live => present.Where(name => State(name) == true).Order(StringComparer.Ordinal);

    internal VrcxBridge.LiveLabels? Labels(VrcxBridge.Snapshot snapshot, long now)
    {
        if (!Sidebar || snapshot.State is not ("ready" or "idle") || snapshot.BadgeToken == null) return null;
        // A temporary Twitch outage needn't disconnect chat. Expire unconfirmed badges separately.
        bool IsLive(string name) => streams.TryGetValue(name, out var item) && item.Live == true && now < item.Due + 30_000;
        var direct = snapshot.SidebarChannels ?? [];
        var indirect = snapshot.SidebarPages ?? [];
        var livePages = new List<int>();
        var platforms = new List<string[]>();
        for (int i = 0; i < indirect.Length; i++)
        {
            if (indirect[i] == null || !pages.Resolved.TryGetValue(indirect[i], out var keys)) continue;
            var names = keys.Where(IsLive).Select(LobbyChannel.Platform).OfType<ChatProvider>()
                .Where(enabled.IsEnabled).Select(provider => provider.Name).Distinct().ToArray();
            if (names.Length == 0) continue;
            livePages.Add(i);
            platforms.Add(names);
        }
        var channels = Enumerable.Range(0, direct.Length).Where(i => direct[i] != null && IsLive(direct[i])).ToArray();
        return new(snapshot.BadgeToken, channels, livePages.ToArray(), platforms.ToArray());
    }

    internal void Removed(string login, bool manual)
    {
        Automatic.Remove(login);
        suspended.Remove(login);
        if (manual) ignored.Add(login);
    }

    internal void JoinFailed(string login, long now) => retryJoin[login] = now + 60_000;

    internal IEnumerable<string> Departures() => Automatic.Where(name =>
        (options.Leave && !present.Contains(name)) ||
        (options.Offline && streams.TryGetValue(name, out var stream) && stream.Live == false));

    internal IEnumerable<string> Additions(ICollection<string> selected, int roomLimit, bool viewers = false)
    {
        if (!options.Join) return [];
        int available = Math.Min(options.Limit - Automatic.Count, roomLimit - selected.Count);
        return Live.Where(name => LobbyChannel.IsTwitch(name) != viewers && !ignored.Contains(name) && !retryJoin.ContainsKey(name) && !selected.Contains(name)).Take(available);
    }

    internal async Task Update(VrcxBridge.Snapshot snapshot, long now,
        Func<IEnumerable<string>, CancellationToken, Task<HashSet<string>>>? check, CancellationToken stop)
    {
        bool ready = snapshot.State == "ready";
        if (ready || snapshot.State == "idle") lastSnapshot = now;
        else
        {
            status = snapshot.State switch
            {
                "missing" => "Install the VRCX bridge, then restart VRCX.",
                "disconnected" => "Waiting for VRCX to start.",
                "unsupported" => "This VRCX version does not expose the lobby.",
                _ => "No bridge reply. Restart VRCX after installing the bridge."
            };
            // Tolerate a short UI stall without repeatedly parting and joining.
            if (now - lastSnapshot < 20_000) return;
        }

        present = ready ? (snapshot.Channels ?? []).Where(Enabled)
            .ToHashSet(StringComparer.Ordinal) : [];
        // A friend can be streaming in a different instance. Only the lobby set
        // controls suggestions, auto-joins and departures, even for shared links.
        bool sidebar = Sidebar && (ready || snapshot.State == "idle");
        var tracked = new HashSet<string>(present);
        if (sidebar) tracked.UnionWith((snapshot.SidebarChannels ?? []).Where(Enabled));
        if (options.CheckPages)
        {
            string[] lobbyPages = ready ? snapshot.Pages ?? [] : [];
            string[] friendPages = sidebar ? snapshot.SidebarPages ?? [] : [];
            pages.IncludeChannels(lobbyPages.Concat(friendPages).Distinct().ToArray(), tracked, now, stop);
            foreach (string page in lobbyPages)
                if (page != null && pages.Resolved.TryGetValue(page, out var keys)) present.UnionWith(keys.Where(Enabled));
        }
        ignored.IntersectWith(present);
        foreach (var name in retryJoin.Keys.Where(n => !present.Contains(n) || retryJoin[n] <= now).ToArray())
            retryJoin.Remove(name);
        if (!options.Leave) tracked.UnionWith(Automatic);
        tracked.RemoveWhere(key => !Enabled(key));
        foreach (var name in streams.Keys.Where(n => !tracked.Contains(n)).ToArray()) streams.Remove(name);
        PollViewers(tracked, now, stop);
        var due = tracked.Where(LobbyChannel.IsTwitch).Where(n => !streams.TryGetValue(n, out var cached) || now >= cached.Due).ToArray();
        if (check != null && due.Length > 0 && now >= retryAfter)
        {
            try
            {
                var live = await check(due, stop);
                stop.ThrowIfCancellationRequested();
                foreach (string name in due) streams[name] = (live.Contains(name), now + 1000L * options.Seconds);
            }
            catch (Exception) when (!stop.IsCancellationRequested)
            {
                // A failed check is not evidence that a stream ended.
                retryAfter = now + 30_000;
            }
        }
        if (ready)
            status = $"{snapshot.Loaded}/{snapshot.Players} profiles loaded · {present.Count} channel links · {Live.Count()} live"
                + (options.CheckNotes && snapshot.NoteChannels > 0 ? $"\nFrom notes and memos · {snapshot.NoteChannels}" : "")
                + (options.CheckPages && snapshot.Pages == null ? "\nRestart VRCX to load profile page support." : pages.Status)
                + (options.Join ? "" : "\nChoose channels on each platform tab.");
        else if (snapshot.State == "idle") status = "Waiting for a VRChat instance.";
        if (sidebar && snapshot.BadgeToken != null) status += "\nFriends sidebar live labels active.";
        if (checking.Count > 0) status += $"\nChecking {checking.Count} public stream pages…";
        if (now < retryAfter) status += "\nTwitch check failed. Retrying shortly.";
    }

    // Probes run between scans. Never wait for a browser before updating
    // Twitch or expiring departed players. Oldest due pages go first.
    private void PollViewers(HashSet<string> tracked, long now, CancellationToken stop)
    {
        if (probe == null) return;
        foreach (var (key, task) in checking.Where(pair => pair.Value.IsCompleted).ToArray())
        {
            checking.Remove(key);
            if (!tracked.Contains(key)) continue;
            bool? live = task.IsCompletedSuccessfully ? task.Result : null;
            streams[key] = (live, now + 1000L * options.Seconds);
        }
        var pending = tracked.Where(key => !LobbyChannel.IsTwitch(key) && !checking.ContainsKey(key)
                && now >= streams.GetValueOrDefault(key).Due)
            .OrderByDescending(present.Contains).ThenBy(key => streams.GetValueOrDefault(key).Due);
        foreach (string key in pending.Take(2 - checking.Count))
            checking[key] = CheckPage(LobbyChannel.Viewer(key)!, stop);
    }

    private async Task<bool?> CheckPage(ChatTarget target, CancellationToken stop)
    {
        try { return await probe!(target, stop); }
        catch (Exception) when (!stop.IsCancellationRequested)
        {
            // A timeout or consent screen is neither a live signal nor an end event.
            return null;
        }
    }
}

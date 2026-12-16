using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Text;
using System.Text.Json;
using NUnit.Framework;

namespace ChatAvi;

public class LobbyTests
{
    [Test]
    public async Task DiscoveryOptionsApplyWithoutLosingJoinedOrManuallyRemovedRooms()
    {
        var options = new LobbyOptions(Enabled: true, Limit: 1);
        var lobby = new LobbyDiscovery(options);
        var snapshot = new VrcxBridge.Snapshot("ready", 3, 3, ["auto", "ignored", "extra"]);
        await lobby.Update(snapshot, 0, (keys, _) => Task.FromResult(keys.ToHashSet()), default);
        lobby.Automatic.Add("auto");
        lobby.Removed("ignored", manual: true);
        Assert.That(lobby.Additions([], 60), Is.Empty);
        lobby.ApplyOptions(options with { Limit = 2, Seconds = 15, CheckNotes = false, Sidebar = false });
        Assert.That(lobby.Additions(["auto"], 60), Is.EqualTo(new[] { "extra" }));
        Assert.That(lobby.Sidebar || lobby.CheckNotes, Is.False);
        await lobby.Update(snapshot, 15_000, (_, _) => Task.FromResult(new HashSet<string>()), default);
        Assert.That(lobby.Departures(), Is.EqualTo(new[] { "auto" }));
        lobby.WorldChanged(loading: true);
        lobby.ApplyOptions(options with { Offline = false, Leave = false });
        Assert.That(lobby.Loading || lobby.Paused("auto"), Is.False);
        Assert.That(lobby.Departures(), Is.Empty);
        Assert.That(lobby.Automatic, Does.Contain("auto"));
    }

    [TestCase(true)]
    [TestCase(false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public async Task ScriptAndWindowsPipeRoundTrip(bool checkNotes, bool viewers = false)
    {
        string folder = Directory.CreateTempSubdirectory("ChatAviTest").FullName;
        string path = Path.Combine(folder, "custom.js");
        string name = "ChatAvi-Test-" + Guid.NewGuid().ToString("N");
        var bridge = new VrcxBridge(path, name);
        const string existing = "// unrelated script without final newline";
        File.WriteAllText(path, existing);
        bridge.SetInstalled(true);
        bridge.SetInstalled(true);
        Assert.That(bridge.Installed);
        using var timeout = new CancellationTokenSource(10000);
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var pending = bridge.ReadLobby(timeout.Token, checkNotes, sidebar: true,
            platforms: viewers ? ["YouTube", "Kick", "TikTok", "Fansly"] : null);
        await server.WaitForConnectionAsync(timeout.Token);
        var bytes = new byte[512];
        int length = await server.ReadAsync(bytes, timeout.Token);
        Assert.That(bytes[length - 1], Is.Zero);
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MockVrcx.js"));
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(Encoding.UTF8.GetString(bytes, 0, length - 1));
        using var node = Process.Start(start)!;
        string result = await node.StandardOutput.ReadToEndAsync(timeout.Token);
        await node.WaitForExitAsync(timeout.Token);
        Assert.That(node.ExitCode, Is.Zero);
        await server.WriteAsync(Encoding.UTF8.GetBytes("{}\0" + result[..35]), timeout.Token);
        await server.WriteAsync(Encoding.UTF8.GetBytes(result[35..]), timeout.Token);
        var snapshot = await pending;
        Assert.That(snapshot.State, Is.EqualTo("ready"));
        Assert.That(snapshot.Players, Is.EqualTo(6));
        Assert.That(snapshot.Loaded, Is.EqualTo(4));
        var pages = new List<string> { "linktr.ee/Creator", "example.carrd.co", "bio.link/example" };
        var channels = new List<string> { "some_one", "stream2" };
        if (checkNotes) channels.AddRange(["example_9", "memo_only", "second_memo", "from_sync"]);
        else pages.Add("linktr.ee/skip_with_memo");
        if (viewers)
        {
            channels = ["Kick:some_one", "YouTube:@example", "TikTok:@alice", "Fansly:example"];
            if (checkNotes) channels.AddRange(["Kick:friend", "YouTube:AbCDEFG_H-1", "TikTok:@other", "Fansly:guest"]);
            else Assert.That(snapshot.SidebarChannels, Does.Not.Contain("Kick:friend"));
            if (checkNotes) pages.Add("linktr.ee/skip_with_memo");
            Assert.That(snapshot.SidebarChannels, Is.EquivalentTo(channels));
        }
        else
        {
            Assert.That(snapshot.SidebarChannels, Does.Contain("stream2"));
            Assert.That(snapshot.SidebarChannels!.Contains("absent"), Is.EqualTo(checkNotes));
        }
        Assert.That(snapshot.Pages, Is.EqualTo(pages));
        Assert.That(snapshot.Channels, Is.EquivalentTo(channels));
        Assert.That(snapshot.NoteChannels, Is.EqualTo(checkNotes ? (viewers ? 4 : 6) : 0));
        Assert.That(snapshot.BadgeToken, Is.Not.Null.And.Not.Empty);
        var lobby = new LobbyDiscovery(new(Join: false, CheckPages: false), modules: new(["Twitch", "Kick"]),
            probe: (target, _) => Task.FromResult<bool?>(target.Address == "some_one"));
        await lobby.Update(snapshot, 0, (_, _) => Task.FromResult(new HashSet<string> { "stream2" }), default);
        await lobby.Update(snapshot, 1, null, default);
        var labels = lobby.Labels(snapshot, 0)!;
        Assert.That(labels.Channels, Is.EqualTo(new[] { Array.IndexOf(snapshot.SidebarChannels!, viewers ? "Kick:some_one" : "stream2") }));
        Assert.That(labels.Pages, Is.Empty);
        server.Disconnect();
        var feedback = bridge.SendLabels(labels, timeout.Token);
        await server.WaitForConnectionAsync(timeout.Token);
        int size = await server.ReadAsync(bytes, timeout.Token);
        await feedback;
        string packet = Encoding.UTF8.GetString(bytes, 0, size);
        Assert.That(packet, Does.StartWith("{\"Type\":\"ChatAvi.Live.v1\",").And.EndWith("\0"));
        Assert.That(packet, Does.Not.Contain("stream2"));
        Assert.That(JsonSerializer.Deserialize<VrcxBridge.LiveLabels>(packet[..^1])!.Token, Is.EqualTo(snapshot.BadgeToken));
        Assert.That(lobby.Labels(snapshot, 91000)!.Channels, Is.Empty);
        await lobby.Update(snapshot, 92000, (_, _) => Task.FromResult(new HashSet<string>()), default);
        Assert.That(lobby.Labels(snapshot, 92000)!.Channels, Is.Empty);
        bridge.SetInstalled(false);
        Assert.That(File.ReadAllText(path), Is.EqualTo(existing));
        File.Delete(path);
        foreach (var backup in Directory.GetFiles(folder, "custom.js.chatavi-*.bak")) File.Delete(backup);
        Directory.Delete(folder);
    }

    [Test]
    public async Task SidebarFriendsCannotAutoJoinOrKeepARoomOpen()
    {
        var lobby = new LobbyDiscovery(new());
        var snapshot = new VrcxBridge.Snapshot("ready", 1, 1, ["local"], BadgeToken: "test",
            SidebarChannels: ["remote", "local"]);
        Task<HashSet<string>> Live(IEnumerable<string> names, CancellationToken stop) => Task.FromResult(names.ToHashSet());
        await lobby.Update(snapshot, 0, Live, default);
        Assert.That(lobby.Additions([], 75), Is.EqualTo(new[] { "local" }));
        Assert.That(lobby.Labels(snapshot, 0)!.Channels, Is.EqualTo(new[] { 0, 1 }));
        lobby.Automatic.Add("local");
        snapshot = snapshot with { State = "idle", Channels = [], SidebarChannels = ["local", "remote", "new"] };
        await lobby.Update(snapshot, 5000, Live, default);
        Assert.That(lobby.Departures(), Is.EqualTo(new[] { "local" }));
        Assert.That(lobby.Live, Is.Empty);
        Assert.That(lobby.Labels(snapshot, 5000)!.Channels, Is.EqualTo(new[] { 0, 1, 2 }));
        var disabled = new LobbyDiscovery(new(Sidebar: false));
        await disabled.Update(snapshot, 0, (_, _) => throw new AssertionException("Unexpected lookup"), default);
        Assert.That(disabled.Labels(snapshot, 0), Is.Null);
        Assert.That(disabled.Status, Does.Not.Contain("failed"));
    }

    [Test]
    public async Task ManualAndRemovedChannelsSurviveRechecks()
    {
        var lobby = new LobbyDiscovery(new(Limit: 1));
        var snapshot = new VrcxBridge.Snapshot("ready", 3, 3, ["manual", "auto", "extra", "auto"]);
        int calls = 0;
        Task<HashSet<string>> Check(IEnumerable<string> names, CancellationToken stop)
        {
            calls++;
            return Task.FromResult(names.ToHashSet());
        }
        await lobby.Update(snapshot, 0, Check, default);
        Assert.That(lobby.Additions(["manual"], 75), Is.EqualTo(new[] { "auto" }));
        lobby.Automatic.Add("auto");
        Assert.That(lobby.Additions(["manual", "auto"], 75), Is.Empty);
        lobby.Removed("auto", true);
        await lobby.Update(snapshot, 4000, Check, default);
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(lobby.Additions(["manual"], 75), Is.EqualTo(new[] { "extra" }));
        lobby.Automatic.Add("extra");
        await lobby.Update(snapshot, 60000, (_, _) => throw new IOException(), default);
        Assert.That(lobby.Departures(), Is.Empty);
        await lobby.Update(snapshot, 90000, (_, _) => Task.FromResult(new HashSet<string>()), default);
        Assert.That(lobby.Departures(), Is.EqualTo(new[] { "extra" }));
        await lobby.Update(new("idle"), 94000, Check, default);
        Assert.That(lobby.Live, Is.Empty);
        await lobby.Update(snapshot, 98000, Check, default);
        lobby.Removed("extra", false);
        Assert.That(lobby.Additions(["manual"], 75), Is.EqualTo(new[] { "auto" }));
    }

    [Test]
    public async Task FailedRoomDoesNotBlockOthersAndSuggestionsNeverJoin()
    {
        var lobby = new LobbyDiscovery(new(Limit: 1));
        var snapshot = new VrcxBridge.Snapshot("ready", 2, 2, ["first", "second"]);
        Task<HashSet<string>> Live(IEnumerable<string> names, CancellationToken stop) => Task.FromResult(names.ToHashSet());
        await lobby.Update(snapshot, 0, Live, default);
        lobby.JoinFailed("first", 0);
        await lobby.Update(snapshot, 4000, Live, default);
        Assert.That(lobby.Additions([], 75), Is.EqualTo(new[] { "second" }));
        await lobby.Update(snapshot, 60000, Live, default);
        Assert.That(lobby.Additions([], 75), Is.EqualTo(new[] { "first" }));
        var suggestions = new LobbyDiscovery(new(Join: false));
        await suggestions.Update(snapshot, 0, Live, default);
        Assert.That(suggestions.Live, Is.EqualTo(snapshot.Channels));
        Assert.That(suggestions.Additions([], 75), Is.Empty);
    }

    [Test]
    public async Task DifferentProfilesAndStreamTransitions()
    {
        var lobby = new LobbyDiscovery(new());
        var snapshot = new VrcxBridge.Snapshot("ready", 2, 2, ["shared", "shared"]);
        Task<HashSet<string>> Live(IEnumerable<string> names, CancellationToken stop) => Task.FromResult(names.ToHashSet());
        await lobby.Update(snapshot, 0, (_, _) => Task.FromResult(new HashSet<string>()), default);
        Assert.That(lobby.Additions([], 75), Is.Empty);
        await lobby.Update(snapshot, 60000, Live, default);
        Assert.That(lobby.Additions([], 75), Is.EqualTo(new[] { "shared" }));
        lobby.Automatic.Add("shared");
        await lobby.Update(new("ready", 1, 1, ["shared"]), 65000, Live, default);
        Assert.That(lobby.Departures(), Is.Empty);
        await lobby.Update(new("ready", 0, 0, []), 70000, Live, default);
        Assert.That(lobby.Departures(), Is.EqualTo(new[] { "shared" }));
    }

    [Test]
    public async Task LostBridgeHasGracePeriodAndLeaveCanBeDisabled()
    {
        foreach (bool leave in new[] { true, false })
        {
            var lobby = new LobbyDiscovery(new(Leave: leave));
            lobby.Automatic.Add("auto");
            Task<HashSet<string>> Live(IEnumerable<string> names, CancellationToken stop) => Task.FromResult(names.ToHashSet());
            await lobby.Update(new("ready", 1, 1, ["auto"]), 1000, Live, default);
            await lobby.Update(new("disconnected"), 12000, Live, default);
            Assert.That(lobby.Departures(), Is.Empty);
            await lobby.Update(new("disconnected"), 22000, Live, default);
            Assert.That(lobby.Departures().Any(), Is.EqualTo(leave));
        }
    }

    private sealed class Store : ITwitchSignInStore
    {
        public Task<IDisposable> Lock(CancellationToken stop) => Task.FromResult<IDisposable>(new MemoryStream());
        public (string Access, string Refresh)? Load() => ("access", "refresh");
        public void Save(string access, string refresh) => throw new InvalidOperationException();
        public void Clear() => throw new InvalidOperationException();
    }

    private sealed class Twitch : HttpMessageHandler
    {
        public readonly List<int> Batches = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            var uri = request.RequestUri!;
            object body;
            if (uri.AbsolutePath == "/oauth2/validate")
                body = new { client_id = "client", user_id = "viewer", login = "viewer", expires_in = 3600, scopes = new[] { "user:read:chat" } };
            else
            {
                Assert.That(uri.AbsolutePath, Is.EqualTo("/helix/streams"));
                Assert.That(request.Headers.Authorization!.ToString(), Is.EqualTo("Bearer access"));
                var args = uri.Query.Split('&');
                Assert.That(args[0], Is.EqualTo("?first=100"));
                Batches.Add(args.Length - 1);
                body = new { data = new[] { new { user_login = args[1].Split('=')[1], type = "live" },
                    new { user_login = "unrelated", type = "live" } } };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }

    [Test]
    public async Task LiveLookupBatchesWithChatOnlyGrant()
    {
        var handler = new Twitch();
        using var http = new HttpClient(handler);
        var chat = new TwitchChat("client", Array.Empty<string>(), ChatArtwork.FromJson("{\"channel\":\"test\",\"columns\":1,\"items\":[]}"),
            new ChatBotFilter(), new Store(), http);
        await chat.SignInForDiscovery((_, _) => Assert.Fail(), default);
        Assert.That(await chat.GetLiveChannels(["invalid&login"], default), Is.Empty);
        var result = await chat.GetLiveChannels(Enumerable.Range(0, 101).Select(i => "room" + i).Append("ROOM0"), default);
        Assert.That(handler.Batches, Is.EqualTo(new[] { 100, 1 }));
        Assert.That(result, Is.EquivalentTo(new[] { "room0", "room100" }));
    }
}

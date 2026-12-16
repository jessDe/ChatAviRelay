using NUnit.Framework;

namespace ChatAvi;

public class LobbyPlatformTests
{
    [Test]
    public async Task BrowserChecksRequireLiveEvidence()
    {
        var start = new System.Diagnostics.ProcessStartInfo("node")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MockLiveStatus.js"));
        using var node = System.Diagnostics.Process.Start(start)!;
        await node.StandardInput.WriteAsync(RelayResources.ReadText("Sources.LiveStatus.js"));
        node.StandardInput.Close();
        await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(node.ExitCode, Is.Zero);
    }

    [Test]
    public void ProfilePageSelectsOwnersPerSite()
    {
        const string page = """
            <a href="https://twitch.tv/one">Profile</a>
            <a href="https://kick.com/partner">Partner</a>
            <a href="https://kick.com/ONE?utm=test" rel="me">Me</a>
            <a href="https://youtube.com/@One/live">YouTube</a>
            <a href="https://fansly.com/chatroom/123">Chat</a>
            <a href="https://fansly.com/Real">Owner</a>
            <a href="https://kick.com.evil/test">Bad link</a>
            <a href="https://tiktok.com/@one">Ambiguous</a>
            <a href="https://tiktok.com/@two">Ambiguous</a>
            """;
        Assert.That(ProfilePages.ParseChannels(page),
            Is.EquivalentTo(new[] { "one", "Kick:one", "YouTube:@one", "Fansly:real" }));
    }

    [Test]
    public async Task ViewerOnlyRespectsModulesLimitsAndManualRemoval()
    {
        var modules = new ChatModules(["Kick", "TikTok"]);
        var checkedKeys = new List<string>();
        var discovery = new LobbyDiscovery(new(Limit: 1), modules: modules, probe: (target, _) =>
        {
            checkedKeys.Add(target.Key);
            return Task.FromResult<bool?>(true);
        });
        var roster = new VrcxBridge.Snapshot("ready", Channels: ["one", "Kick:one", "Kick:one", "TikTok:@one",
            "Fansly:other", "Kick:../bad", "YouTube:@two", "Kick:browse"], BadgeToken: "test",
            SidebarChannels: ["TikTok:@friend", "Kick:one"]);
        await discovery.Update(roster, 0, null, default);
        Assert.That(checkedKeys, Is.EquivalentTo(new[] { "Kick:one", "TikTok:@one" }));
        Assert.That(discovery.Live, Is.Empty);
        await discovery.Update(roster, 4000, null, default);
        await discovery.Update(roster, 8000, null, default);
        Assert.That(discovery.Labels(roster, 8000)!.Channels, Is.EquivalentTo(new[] { 0, 1 }));
        Assert.That(discovery.Live, Is.EquivalentTo(new[] { "Kick:one", "TikTok:@one" }));
        Assert.That(discovery.Additions([], 75), Is.Empty);
        Assert.That(discovery.Additions([], 75, true), Is.EqualTo(new[] { "Kick:one" }));
        discovery.Automatic.Add("Kick:one");
        Assert.That(discovery.Additions([], 75, true), Is.Empty);
        discovery.Removed("Kick:one", manual: true);
        Assert.That(discovery.Additions([], 75, true), Is.EqualTo(new[] { "TikTok:@one" }));
        discovery.Automatic.Add("TikTok:@one");
        await discovery.Update(roster with { Channels = [] }, 12000, null, default);
        Assert.That(discovery.Departures(), Is.EqualTo(new[] { "TikTok:@one" }));
    }

    [Test]
    public async Task MixedChecksNeverSendViewerKeysToTwitchAndOnlyConfirmedEndRemoves()
    {
        int count = 0;
        var discovery = new LobbyDiscovery(new(Limit: 1), modules: new(["Twitch", "Kick"]),
            probe: CheckViewer);
        Task<bool?> CheckViewer(ChatTarget target, CancellationToken stop)
        {
            count++;
            return count == 2 ? throw new IOException() : Task.FromResult<bool?>(count == 1);
        }
        var roster = new VrcxBridge.Snapshot("ready", Channels: ["one", "Kick:one"]);
        var requests = new List<string>();
        Task<HashSet<string>> CheckTwitch(IEnumerable<string> logins, CancellationToken stop)
        {
            requests.AddRange(logins);
            return Task.FromResult(logins.ToHashSet());
        }
        await discovery.Update(roster, 0, CheckTwitch, default);
        await discovery.Update(roster, 4000, CheckTwitch, default);
        discovery.Automatic.Add("Kick:one");
        Assert.That(discovery.Additions([], 75), Is.Empty);
        await discovery.Update(roster, 64000, CheckTwitch, default);
        await discovery.Update(roster, 68000, CheckTwitch, default);
        Assert.That(discovery.Departures(), Is.Empty);
        Assert.That(discovery.State("Kick:one"), Is.Null);
        await discovery.Update(roster, 128000, CheckTwitch, default);
        await discovery.Update(roster, 132000, CheckTwitch, default);
        Assert.That(discovery.Departures(), Is.EqualTo(new[] { "Kick:one" }));
        Assert.That(requests, Is.EqualTo(new[] { "one", "one", "one" }));
    }
}

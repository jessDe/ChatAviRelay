using System.Net;
using System.Text;
using NUnit.Framework;

namespace ChatAvi;

public class ProfilePageTests
{
    [Test]
    public void ReadsOnlyDirectTwitchDestinations()
    {
        const string page = """
            <a href="https://redirect.example/?dest=https://twitch.tv/other">redirect</a>
            <a href="https://twitch.tv.evil.example/fake">fake</a>
            <a href="https://www.twitch.tv/directory">directory</a>
            <a href="https://twitch.tv/videos/123">clip</a>
            <script>window.fake = 'https://twitch.tv/other'</script>
            <a href="https://www.Twitch.tv/Creator_1/?source=abc&amp;ref=other">stream</a>
            <a href="//twitch.tv/creator_1">duplicate</a>
            """;
        Assert.That(ProfilePages.Parse(page), Is.EqualTo("creator_1"));
        Assert.That(ProfilePages.Parse(page + "<a href='https://twitch.tv/another'>Other</a>"), Is.Null);
    }

    [Test]
    public void PrioritizesSocialProfileOverPromotionalLinks()
    {
        const string page = """
            <a href='https://twitch.tv/partner'>a partner</a>
            <script type="application/ld+json">
              {"mainEntity":{"sameAs":["https://x.com/name","https:\/\/twitch.tv\/Primary"]}}
            </script>
            """;
        Assert.That(ProfilePages.Parse(page), Is.EqualTo("primary"));
    }

    private sealed class PageHandler : HttpMessageHandler
    {
        internal readonly TaskCompletionSource<HttpResponseMessage> Pending = new();
        internal readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Pending.Task.WaitAsync(stop);
        }
    }

    [Test]
    public async Task SidebarShowsOnlyEnabledLivePlatformsFromEachProfilePage()
    {
        using var handler = new PageHandler();
        using var client = new HttpClient(handler);
        handler.Pending.SetResult(new(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                <a href="https://twitch.tv/artist">Twitch</a>
                <a href="https://kick.com/artist">Kick</a>
                <a href="https://www.youtube.com/@artist">YouTube</a>
                <a href="https://fansly.com/artist">Fansly</a>
                """, Encoding.UTF8, "text/html")
        });
        var lobby = new LobbyDiscovery(new(), client, new(["Twitch", "Kick", "YouTube"]),
            (target, _) => Task.FromResult<bool?>(target.Provider == ChatProviders.Kick));
        var snapshot = new VrcxBridge.Snapshot("idle", BadgeToken: "test",
            SidebarPages: ["invalid", "linktr.ee/artist"]);
        for (int i = 0; i < 3; i++)
            await lobby.Update(snapshot, i, (names, _) => Task.FromResult(names.ToHashSet()), default);
        var labels = lobby.Labels(snapshot, 3)!;
        Assert.That(labels.Pages, Is.EqualTo(new[] { 1 }));
        Assert.That(labels.PagePlatforms!.Single(), Is.EquivalentTo(new[] { "Twitch", "Kick" }));
        Assert.That(lobby.Live, Is.Empty);
        Assert.That(lobby.Labels(snapshot, 100000)!.PagePlatforms, Is.Empty);
    }

    [Test]
    public async Task CachedPagesDoNotKeepDepartedPlayers()
    {
        using var handler = new PageHandler();
        using var client = new HttpClient(handler);
        var lobby = new LobbyDiscovery(new(), client);
        var snapshot = new VrcxBridge.Snapshot("ready", 2, 2, ["direct"],
            ["linktr.ee/Creator", "linktr.ee/Creator", "linktr.ee/../path", "linktr.ee.evil/Creator",
             "linktr.ee@localhost/Creator", "127.0.0.1/test", "beacons.ai/test?redirect=evil"]);
        snapshot = snapshot with { BadgeToken = "test", SidebarChannels = ["direct"],
            SidebarPages = ["linktr.ee/Creator", "linktr.ee/Creator"] };
        Task<HashSet<string>> Live(IEnumerable<string> names, CancellationToken stop) => Task.FromResult(names.ToHashSet());
        await new LobbyDiscovery(new(CheckPages: false), client).Update(snapshot, 0, Live, default);
        Assert.That(handler.Requests, Is.Empty);
        await lobby.Update(snapshot, 0, Live, default);
        Assert.That(lobby.Live, Is.EqualTo(new[] { "direct" }));
        await lobby.Update(new("idle"), 4000, Live, default);
        handler.Pending.SetResult(new(HttpStatusCode.OK)
        {
            Content = new StringContent("<a href='https://twitch.tv/recovered'>Live</a>", Encoding.UTF8, "text/html")
        });
        await lobby.Update(new("idle"), 8000, Live, default);
        Assert.That(lobby.Live, Is.Empty);
        for (int i = 0; i < 50 && !lobby.Live.Contains("recovered"); i++)
        {
            await lobby.Update(snapshot, 12000, Live, default);
            await Task.Delay(10);
        }
        Assert.That(lobby.Live, Is.EquivalentTo(new[] { "recovered", "direct" }));
        var labels = lobby.Labels(snapshot, 12000)!;
        Assert.That(labels.Channels, Is.EqualTo(new[] { 0 }));
        Assert.That(labels.Pages, Is.EqualTo(new[] { 0, 1 }));
        Assert.That(labels.PagePlatforms, Is.EqualTo(new[] { new[] { "Twitch" }, new[] { "Twitch" } }));
        lobby.Automatic.Add("recovered");
        await lobby.Update(snapshot with { Pages = [] }, 16000, Live, default);
        Assert.That(lobby.Departures(), Is.EqualTo(new[] { "recovered" }));
        Assert.That(lobby.Labels(snapshot, 16000)!.Pages, Is.EqualTo(new[] { 0, 1 }));
        Assert.That(lobby.Live, Is.EqualTo(new[] { "direct" }));
        Assert.That(handler.Requests, Is.EqualTo(new[] { "https://linktr.ee/Creator" }));
    }

    [Test]
    public void BlockedPagesAreCountedAndRetriedOnlyAfterCooldown()
    {
        using var handler = new PageHandler();
        using var client = new HttpClient(handler);
        handler.Pending.SetResult(new(HttpStatusCode.Forbidden));
        var resolver = new ProfilePages(client);
        var channels = new HashSet<string>();
        resolver.IncludeChannels(["beacons.ai/user"], channels, 0, default);
        resolver.IncludeChannels(["beacons.ai/user"], channels, 299999, default);
        Assert.That(resolver.Status, Does.Contain("1 unavailable"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(channels, Is.Empty);
        resolver.IncludeChannels(["beacons.ai/user"], channels, 300000, default);
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
    }

    [Explicit("Checks public examples over the network")]
    [TestCase("linktr.ee/dansgaming", "dansgaming")]
    [TestCase("azukitou.carrd.co", "azukitou")]
    [TestCase("beacons.ai/contact_spoopam", "spoopam")]
    public async Task PublicPages(string page, string expected)
    {
        var resolver = new ProfilePages();
        var channels = new HashSet<string>();
        for (int i = 0; i < 100; i++)
        {
            resolver.IncludeChannels([page], channels, 0, default);
            if (resolver.Status.Contains("1/1")) break;
            await Task.Delay(100);
        }
        if (resolver.Status.Contains("unavailable")) Assert.Ignore("The public page was unavailable to the HTTP client.");
        Assert.That(channels, Is.EquivalentTo(new[] { expected }));
    }
}

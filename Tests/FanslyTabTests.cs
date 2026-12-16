using System.Net;
using System.Text;
using NUnit.Framework;

namespace ChatAvi;

internal sealed class FanslyTabTests
{
    [Test]
    public async Task BrowserPairingIsLocalAndScopedToOneManualRoom()
    {
        var target = ChatProviders.Restore("Fansly:example")!;
        var feed = new ViewerFeed(target, new(), _ => null, (_, _) => {}, () => false);
        var posts = new List<LivePost>();
        var removed = new List<ChatRemoval>();
        string? code = null;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var source = new FanslyTabSource(target, feed, value => code = value);
        var listener = source.Listen(new(posts.Add, removed.Add, _ => {}), stop.Token);
        if (listener.IsCompleted) await listener;
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
        var pair = code!.Split('-');
        async Task<HttpStatusCode> Send(string key, string room, string? content = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{pair[0]}/chatavi/");
            request.Headers.Add("X-ChatAvi-Key", key);
            request.Headers.Add("X-ChatAvi-Room", room);
            if (content != null) request.Content = new StringContent(content, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, stop.Token);
            return response.StatusCode;
        }

        try
        {
            const string room = "/live/example";
            const string chat = """{"state":"ready","rows":[{"id":"123","name":"Human","parts":[{"text":"hi"}]}]}""";
            Assert.That(await Send("wrong", room, chat), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await Send(pair[1], "/messages", chat), Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await Send(pair[1], "/live/other", chat), Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(await Send(pair[1], room), Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(await Send(pair[1], room, chat.Replace("ready", "action")), Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(posts, Is.Empty);
            Assert.That(await Send(pair[1], room, chat), Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(await Send(pair[1], room, chat), Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(posts.Count, Is.EqualTo(1));
            Assert.That(posts[0].Channel, Is.EqualTo(target.Key));
            await Send(pair[1], room, """{"state":"ready","rows":[{"id":"123","deleted":true}]}""");
            Assert.That(removed.Count, Is.EqualTo(1));
        }
        finally
        {
            stop.Cancel();
            try { await listener; } catch (OperationCanceledException) { }
        }
        Assert.That(code, Is.Null);
    }
}

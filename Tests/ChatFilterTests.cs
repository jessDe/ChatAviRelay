using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace ChatAvi;

internal sealed class ChatFilterTests
{
    [TestCase("HarDKitty_")]
    [TestCase(" @hardkitty_ ")]
    [TestCase("HARDKITTY_")]
    public void PermanentAccountCannotBeRemoved(string handle)
    {
        var filter = new ChatBotFilter();
        filter.Set("");
        filter.SetBannedWords("");
        Assert.That(filter.Ignores(handle), Is.True);
        Assert.That(filter.BlocksMessage($"hello {handle}!"), Is.True);
        Assert.That(filter.Ignores("hardkitty_fan"), Is.False);
        Assert.That(filter.BlocksMessage("hardkitty_fan"), Is.False);
        Assert.That(filter.Ignores("Nightbot"), Is.False);
    }

    [TestCase("Hello, CAT!", true)]
    [TestCase("catalog or bobcat", false)]
    [TestCase("catalog, then cat.", true)]
    [TestCase("a BAd \n\t PHRASE", true)]
    [TestCase("bad phrases", false)]
    [TestCase("ca\u200bt", true)]
    [TestCase("C++ is literal", true)]
    [TestCase("ccccc", false)]
    [TestCase("café", true)]
    [TestCase("longcafé", false)]
    [TestCase("", false)]
    public void WordsAndPhrasesAreLiteralAndCaseInsensitive(string input, bool blocked)
    {
        var filter = new ChatBotFilter();
        filter.SetBannedWords(" , cat, CAT\r\nbad phrase; C++\n café ");
        Assert.That(filter.BlocksMessage(input), Is.EqualTo(blocked));
        filter.SetBannedWords("");
        Assert.That(filter.BlocksMessage(input), Is.False);
    }

    [TestCase("Kick:channel")]
    [TestCase("TikTok:@channel")]
    [TestCase("YouTube:@channel")]
    [TestCase("Fansly:channel")]
    public void ViewerFiltersBeforeQueueingAndStillForwardsDeletes(string key)
    {
        var posts = new List<LivePost>();
        var removes = new List<ChatRemoval>();
        var sink = new ChatSink(posts.Add, removes.Add, _ => { });
        var filter = new ChatBotFilter();
        filter.Set("");
        var feed = new ViewerFeed(ChatProviders.Restore(key)!, filter,
            _ => throw new AssertionException("Unexpected image lookup"), (_, _) => { }, () => false);
        var row = new ViewerRow("1", "Viewer", [new("Hello")]);
        feed.Deliver(row with { Name = "@hardkitty_" }, sink);
        feed.Deliver(row with { Id = "2", User = "HARDKITTY_" }, sink);
        filter.SetBannedWords("spam link");
        feed.Deliver(row with { Id = "3", Parts = [new("a sp"), new("am "), new("link!")] }, sink);
        feed.Deliver(row with { Id = "4" }, sink);
        feed.Deliver(row with { Id = "4", Deleted = true, Name = "HarDKitty_" }, sink);
        Assert.That(posts.Single().Id, Is.EqualTo(key + "/4"));
        Assert.That(removes.Single().Matches(posts.Single().Format()), Is.True);
    }

    [Test]
    public void TwitchFiltersChatAndAlertsBeforeDeferredFormatting()
    {
        var filter = new ChatBotFilter();
        filter.Set("");
        filter.SetBannedWords("bad phrase");
        var client = new TwitchChat("client", "puck", ChatArtwork.Current, filter);
        var queued = new List<string>();
        var deletes = new List<ChatRemoval>();
        client.QueuePost = (data, _, _, _, _) => queued.Add(data.Value<string>("message_id")!);

        void Deliver(string id, object fields, string type = "channel.chat.message")
        {
            var data = JObject.FromObject(fields);
            data["message_id"] = id;
            data["broadcaster_user_login"] = "puck";
            var frame = JObject.FromObject(new { payload = new { subscription = new { type }, @event = data } });
            client.Deliver(frame, _ => Assert.Fail("Unexpected direct delivery"), deletes.Add);
        }

        var message = new { text = "hello" };
        Deliver("1", new { chatter_user_login = "hardkitty_", chatter_user_name = "Other", message });
        Deliver("2", new { chatter_user_login = "other", chatter_user_name = "HarDKitty_", message });
        Deliver("3", new { message = new { text = "bad phrase!" }, cheer = new { bits = 100 } });
        Deliver("4", new { notice_type = "resub", resub = new { cumulative_months = 2 },
            message = new { fragments = new[] { new { text = "BAD " }, new { text = "phrase" } } } }, TwitchSupport.Notice);
        Deliver("5", new { notice_type = "sub_gift", sub_gift = new { recipient_user_name = "HarDKitty_" } }, TwitchSupport.Notice);
        Deliver("6", new { message });
        Deliver("6", new { chatter_user_login = "hardkitty_" }, "channel.chat.message_delete");
        Assert.That(queued, Is.EqualTo(new[] { "6" }));
        Assert.That(deletes, Has.Count.EqualTo(1));
    }
}

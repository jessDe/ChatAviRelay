using System.Text.Json;
using NUnit.Framework;

namespace ChatAvi;

internal sealed class LiveSourceTests
{
    [TestCase("Twitch","https://youtu.be/AbCDEFG_H-1?si=discard","YouTube:AbCDEFG_H-1")]
    [TestCase("YouTube","https://www.youtube.com/watch?list=X&v=AbCDEFG_H-1&t=12","YouTube:AbCDEFG_H-1")]
    [TestCase("Twitch","youtube.com/live/AbCDEFG_H-1","YouTube:AbCDEFG_H-1")]
    [TestCase("YouTube","youtube.com/channel/UCabc0123456789012345678","YouTube:channel/UCabc0123456789012345678")]
    [TestCase("YouTube","@Three","YouTube:@three")]
    [TestCase("Twitch","https://www.youtube.com/@Three/live","YouTube:@three")]
    [TestCase("Twitch","https://kick.com/popout/Example/chat","Kick:example")]
    [TestCase("Kick","@Example","Kick:example")]
    [TestCase("Twitch","tiktok.com/@a.b/live?lang=en","TikTok:@a.b")]
    [TestCase("TikTok","A_1","TikTok:@a_1")]
    [TestCase("Twitch","https://www.twitch.tv/PUCK/","Twitch:puck")]
    [TestCase("Twitch","#puck","Twitch:puck")]
    [TestCase("Fansly","@Example_Name","Fansly:example_name")]
    [TestCase("Kick","https://www.fansly.com/Example","Fansly:example")]
    [TestCase("Twitch","https://fansly.com/live/Example?ref=discard","Fansly:example")]
    [TestCase("Fansly","fansly.com/live/123456789012345678","Fansly:123456789012345678")]
    [TestCase("TikTok","https://fansly.com/chatroom/123456789012345678/","Fansly:chatroom/123456789012345678")]
    public void DetectAndRemember(string selected,string input,string key)
    {
        var target=ChatProviders.Parse(input,ChatProviders.All.Single(p=>p.Name==selected))!;
        Assert.That(target.Key,Is.EqualTo(key));
        if(target.Provider==ChatProviders.Twitch) return;
        Assert.That(ChatProviders.Restore(key),Is.EqualTo(target));
        Assert.That(ChatProviders.Parse(target.Page.AbsoluteUri),Is.EqualTo(target));
        Assert.That(ViewerReader.Script(target.Provider),Does.Contain("MutationObserver"));
    }

    [TestCase("https://kick.com.example.com/username")]
    [TestCase("https://www.tiktok.com/@example/live/other")]
    [TestCase("https://kick.com@localhost/test")]
    [TestCase("https://youtube.com/watch?v=short")]
    [TestCase("https://kick.com:8080/test")]
    [TestCase("http://kick.com/test")]
    [TestCase("https://www.youtube.com/redirect?q=abc")]
    [TestCase("https://fansly.com/messages/123")]
    [TestCase("https://fansly.com/messages")]
    [TestCase("https://fansly.com/live/broadcast")]
    [TestCase("https://fansly.com/chatroom/example")]
    [TestCase("https://fansly.com/live/name/other")]
    [TestCase("https://fansly.com.example/live/example")]
    [TestCase("file:///C:/test")]
    public void RejectsUnknownPages(string input) => Assert.That(ChatProviders.Parse(input),Is.Null);

    [TestCase("YouTube:@hello", "https://www.youtube.com/watch?v=AbCDEFG_H-1", ViewerPage.ResolveVideo)]
    [TestCase("YouTube:AbCDEFG_H-1", "https://www.youtube.com/live_chat?v=AbCDEFG_H-1&x=3", ViewerPage.Chat)]
    [TestCase("YouTube:AbCDEFG_H-1", "https://www.youtube.com/live_chat?v=AbCDEFG_H-2", ViewerPage.Other)]
    [TestCase("Kick:test", "https://kick.com/popout/other/chat", ViewerPage.Other)]
    [TestCase("TikTok:@hello", "https://www.tiktok.com/@hello/live?lang=en", ViewerPage.Chat)]
    [TestCase("TikTok:@hello", "https://other.example/@hello/live", ViewerPage.Other)]
    [TestCase("Fansly:example", "https://fansly.com/live/Example", ViewerPage.Chat)]
    [TestCase("Fansly:example", "https://fansly.com/messages", ViewerPage.Other)]
    [TestCase("Fansly:example", "https://fansly.com/live/different", ViewerPage.Other)]
    [TestCase("Fansly:chatroom/123", "https://fansly.com/chatroom/456", ViewerPage.Other)]
    public void ReadsOnlyTheSelectedViewer(string key, string url, ViewerPage expected)
    {
        var target = ChatProviders.Restore(key)!;
        Assert.That(target.Provider.Match(target.Page, new Uri(url)), Is.EqualTo(expected));
    }

    [Test]
    public void MediaIsLimitedToPlatformImages()
    {
        Assert.That(ViewerReader.Image("https://files.kick.com/emotes/1"),Is.Not.Null);
        Assert.That(ViewerReader.Image("https://files.kick.com.localhost/image"),Is.Null);
        Assert.That(ViewerReader.Image("http://files.kick.com/image"),Is.Null);
        Assert.That(ViewerReader.Image("https://127.0.0.1/image"),Is.Null);
    }

    [Test]
    public void MixedFeedsFilterBotsAndScopeModerationToTheRightChannel()
    {
        var messages=new List<LivePost>();
        var removes=new List<ChatRemoval>();
        var sink=new ChatSink(messages.Add,removes.Add,_=>{});
        ViewerFeed Feed(string key)=>new(ChatProviders.Restore(key)!,new(),_=>null,(_,_)=>{},()=>true);
        var kick=Feed("Kick:channel");
        var yt=Feed("YouTube:@channel");
        var tt=Feed("TikTok:@channel");
        var fl=Feed("Fansly:channel");
        var batch=JsonSerializer.Deserialize<ViewerBatch>("""
            {"state":"ready","rows":[{"id":"123","name":"Human","parts":[{"text":"hey"},{"text":" :hi:","image":"https://files.kick.com/emotes/1"}]}]}
            """,ViewerReader.Json);
        var chat=batch!.Rows![0];
        kick.Deliver(chat,sink);
        kick.Deliver(chat,sink);
        yt.Deliver(chat,sink);
        tt.Deliver(chat,sink);
        fl.Deliver(chat,sink);
        fl.Deliver(chat,sink);
        kick.Deliver(chat with { Id="other",Name="@Nightbot" },sink);
        kick.Deliver(chat with { Deleted=true,Name=null,Parts=null },sink);
        Assert.That(messages,Has.Count.EqualTo(4));
        Assert.That(messages.Select(m=>m.Format().Body),Is.All.EqualTo("hey :hi:"));
        Assert.That(messages.Select(m=>m.Format().Origin),Is.Unique);
        Assert.That(messages.Last().Format().SenderPrefix,Does.StartWith("[channel] "));
        Assert.That(messages.Select(m=>removes.Single().Matches(m.Format())),Is.EqualTo(new[]{true,false,false,false}));
        var clear=ChatRemoval.ClearChannel("TikTok:@channel",DateTimeOffset.MaxValue);
        Assert.That(messages.Select(m=>clear.Matches(m.Format())),Is.EqualTo(new[]{false,false,true,false}));
    }

    [Test]
    public void NoLateEventsOrReplayedDeletionsAfterDisconnect()
    {
        var posts=new List<LivePost>();
        var removals=new List<ChatRemoval>();
        var states=new List<string>();
        var sink=new ChatSink(posts.Add,removals.Add,states.Add);
        using var lifetime=new CancellationTokenSource();
        var stopped=sink.Until(lifetime.Token);
        var feed=new ViewerFeed(ChatProviders.Restore("YouTube:@hello")!,new(),_=>null,(_,_)=>{},()=>false);
        var row=new ViewerRow("id","hello",[new("text")]);
        feed.Deliver(row with {Deleted=true},sink);
        feed.Deliver(row,sink);
        lifetime.Cancel();
        feed.Deliver(row with {Id="new"},stopped);
        stopped.Remove(ChatRemoval.Room);
        stopped.Status("late");
        Assert.That(posts,Is.Empty);
        Assert.That(removals,Has.Count.EqualTo(1));
        Assert.That(states,Is.Empty);
    }
}

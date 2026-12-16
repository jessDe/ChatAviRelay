using NUnit.Framework;

namespace ChatAvi;

internal sealed class PlatformIconTests
{
    private static string Mark(ChatProvider p) => char.ConvertFromUtf32(ChatArtwork.SymbolBase +
        ChatArtwork.StreamBase + 1 + Array.IndexOf(ChatProviders.All,p));

    private readonly FeedHistory history = new();
    private readonly PlatformIcons icons = new(Mark);
    private ChatTheme theme;

    private IEnumerable<FeedRow> Wrap(ChatMessage post,string previous) =>
        FeedLayout.WrapPost(post,theme,previous,(_,_)=>8,_=>19);

    private ChatMessage Add(string key,string id, string body="ok", string badges="")
    {
        var post=new ChatMessage("Alex",body,"",badges,id){Channel=key};
        if(key.Contains(':')) post.SetSourceLabel(key.Split(':')[0],"");
        icons.Prepare(post);
        foreach(var line in Wrap(post,history.Latest?.Origin??"")) history.Append(line,post);
        icons.Refresh(history,null,Wrap);
        return post;
    }

    [SetUp]
    public void Reset(){history.Clear();theme=ChatTheme.Classic;icons.SetPlatforms(false,[]);}

    [Test]
    public void EachPlatformHasOneDistinctSmallTile()
    {
        var seen=new HashSet<string>();
        foreach(var platform in ChatProviders.All)
        {
            var pixels=PlatformIcons.Pixels(platform.Tag)!;
            Assert.That(pixels,Has.Length.EqualTo(144));
            Assert.That(pixels[0],Is.Zero);
            Assert.That(pixels.Max(),Is.LessThan(255));
            Assert.That(seen.Add(Convert.ToHexString(pixels)),Is.True);
        }
    }

    [Test]
    public void AddingAndRemovingASilentPlatformUpdatesExistingMessages()
    {
        var badge=char.ConvertFromUtf32(ChatArtwork.SymbolBase+1);
        icons.SetPlatforms(true,[]);
        var twitch=Add("puck","1",badges:badge);
        var local=Add("","2");
        var partner=Add("other","3");
        Assert.That(twitch.SenderPrefix,Is.EqualTo(badge));
        Assert.That(partner.PlatformPrefix,Is.Empty);
        Assert.That(icons.SetPlatforms(true,[ChatProviders.YouTube]),Is.True);
        Assert.That(icons.Refresh(history,null,Wrap),Is.True);
        Assert.That(twitch.SenderPrefix,Is.EqualTo(Mark(ChatProviders.Twitch)+badge));
        Assert.That(local.PlatformPrefix,Is.Empty);
        Assert.That(partner.PlatformPrefix,Is.EqualTo(Mark(ChatProviders.Twitch)));
        var video=Add("YouTube:@example","4");
        Assert.That(video.SenderPrefix,Is.EqualTo(Mark(ChatProviders.YouTube)));
        Assert.That(history.Remove(ChatRemoval.Message("4",video.Channel)),Is.True);
        Assert.That(icons.Refresh(history,null,Wrap),Is.False);
        Assert.That(twitch.SenderPrefix,Is.EqualTo(Mark(ChatProviders.Twitch)+badge));
        Assert.That(icons.SetPlatforms(true,[]),Is.True);
        Assert.That(icons.Refresh(history,null,Wrap),Is.True);
        Assert.That(twitch.SenderPrefix,Is.EqualTo(badge));
        Assert.That(partner.PlatformPrefix,Is.Empty);
    }

    [Test]
    public void ViewerOnlyRoomsCountDistinctPlatformsAndKeepIconsThroughScrolling()
    {
        icons.SetPlatforms(false,[ChatProviders.Kick,ChatProviders.Kick]);
        Assert.That(Add("Kick:example","0").PlatformPrefix,Is.Empty);
        icons.SetPlatforms(false,[ChatProviders.Kick,ChatProviders.Fansly]);
        theme=ChatTheme.Nameplates;
        for(int i=1;i<=FeedLayout.Rows+3;i++)
            Assert.That(Add("Fansly:example",i.ToString()).PlatformPrefix,Is.EqualTo(Mark(ChatProviders.Fansly)));
        Assert.That(icons.Refresh(history,null,Wrap),Is.False);
        Assert.That(icons.SetPlatforms(false,[ChatProviders.Fansly,ChatProviders.Fansly]),Is.True);
        Assert.That(icons.Refresh(history,null,Wrap),Is.True);
        Assert.That(history.Latest!.PlatformPrefix,Is.Empty);
    }

    [Test]
    public void SwitchingToMixedDoesNotInsertUnsentLines()
    {
        var post=new ChatMessage("Alex",new string('x',80),"",""){Channel="puck"};
        var lines=Wrap(post,"").ToArray();
        history.Append(lines[0],post);
        icons.SetPlatforms(true,[ChatProviders.Kick]);
        Assert.That(icons.Refresh(history,post,Wrap),Is.False);
        Assert.That(post.PlatformPrefix,Is.Empty);
        foreach (var line in lines.Skip(1)) history.Append(line,post);
        Assert.That(icons.Refresh(history,null,Wrap),Is.True);
        Assert.That(post.PlatformPrefix,Is.EqualTo(Mark(ChatProviders.Twitch)));
    }

    [Test]
    public void LogoAppearsOnlyOncePerWrappedMessageInEveryTheme()
    {
        icons.SetPlatforms(false,[ChatProviders.TikTok,ChatProviders.Kick]);
        foreach(var style in Enum.GetValues<ChatTheme>())
        {
            theme=style;
            history.Clear();
            Add("TikTok:@hello","1");
            var post=Add("Kick:abc","2",new string('x',80));
            var lines=Enumerable.Range(0,FeedLayout.Rows).Where(r=>history.OwnerAt(r)==post)
                .Select(r=>history.Lines[history.SlotAt(r)]).ToArray();
            Assert.That(lines.Length,Is.GreaterThan(2));
            Assert.That(lines.Count(line=>line.Glyphs.Any(b=>ChatArtwork.IsBank(b))),Is.EqualTo(1),style.ToString());
            Assert.That(lines.Single(line=>line.Glyphs.Any(b=>ChatArtwork.IsBank(b))).IsContinuation,Is.False);
        }
    }
}

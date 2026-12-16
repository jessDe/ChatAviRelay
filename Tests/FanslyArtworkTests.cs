using NUnit.Framework;

namespace ChatAvi;

internal sealed class FanslyArtworkTests
{
    private DirectoryInfo _folder = null!;
    [SetUp] public void SetUp() => _folder = Directory.CreateTempSubdirectory("ChatAviFrames-");
    [TearDown] public void TearDown() => _folder.Delete(true);

    private static byte[] Frame(int channel)
    {
        var bytes = new byte[64 * 64 * 4];
        for (int i = 0; i < bytes.Length; i += 4)
            bytes[i + channel] = bytes[i + 3] = 255;
        return bytes;
    }

    private static async Task Upload(StreamedEmotes stream, int expected)
    {
        using var timeout = new CancellationTokenSource(10000);
        for (int count = 0; count < expected;)
        {
            timeout.Token.ThrowIfCancellationRequested();
            var tile = stream.Next(false);
            if (tile == null) { await Task.Delay(10, timeout.Token); continue; }
            Assert.That(ChatPackets.Artwork(tile), Is.Not.Null);
            stream.Sent(tile);
            count++;
        }
    }

    [Test]
    public async Task DelayedGifAndBadgeRefreshOnePostAndAnimateWithoutRewrapping()
    {
        using var stream = new StreamedEmotes(_folder.FullName, _ => true, () => {});
        var posts = new List<LivePost>();
        Func<ChatMessage>? refresh = null;
        var feed = new ViewerFeed(ChatProviders.Restore("Fansly:test")!, new(), stream.ViewerEmote,
            (_, format) => refresh = format, () => false, stream);
        var sink = new ChatSink(posts.Add, _ => {}, _ => {});
        var row = new ViewerRow("id", "Sender", [new("[GIF]", Art:"gif")], Verified:true);
        feed.Deliver(row, sink);
        var message = posts.Single().Format();
        Assert.That(message.Body, Is.EqualTo("[GIF]"));
        feed.DeliverMedia([new("gif", [Frame(0), Frame(1), Frame(2)])]);
        refresh!();
        await Upload(stream, 2 * StreamedEmotes.Chunks);
        Assert.That(message.RefreshArtwork(refresh()), Is.True);
        Assert.That(ChatArtwork.SlotAt(message.Badges,0), Is.Not.Null);
        int slot = ChatArtwork.SlotAt(message.Body,0)!.Value;
        Assert.That(stream.ImageAt(slot)!.GetPixel(8,8).B, Is.GreaterThan(150));
        await Upload(stream, 2 * StreamedEmotes.Chunks);
        Assert.That(stream.HasMotion, Is.True);
        var line = FeedLayout.Wrap(message, ChatTheme.Nameplates, "").Last();
        var original = line.Glyphs.ToArray();
        var second = stream.FrameGlyphs(line, 1, out bool animated);
        Assert.That(animated, Is.True);
        Assert.That(second, Is.Not.EqualTo(original));
        Assert.That(stream.FrameGlyphs(line, 2, out _), Is.Not.EqualTo(second));
        Assert.That(stream.FrameGlyphs(line, 3, out _), Is.EqualTo(original));
        Assert.That(line.Glyphs, Is.EqualTo(original));
        feed.Deliver(row, sink);
        Assert.That(posts, Has.Count.EqualTo(1));
        stream.SetMode(EmoteStreaming.Off);
        Assert.That(message.RefreshArtwork(refresh()), Is.True);
        Assert.That(message.Body, Is.EqualTo("[GIF]"));
        Assert.That(message.Badges, Is.Empty);
        Assert.That(stream.HasMotion, Is.False);
    }

    [Test]
    public async Task HighQualityUsesTwoPagesAndReleasesSpareFrameForNewArtwork()
    {
        using var stream = new StreamedEmotes(_folder.FullName, _ => true, () => {});
        stream.SetMode(EmoteStreaming.HighQuality);
        var frames = new[] { EmoteSource.FromFrame(Frame(0)), EmoteSource.FromFrame(Frame(1)) };
        Assert.That(stream.FanslyArt(frames), Is.Null);
        await Upload(stream, 4 * StreamedEmotes.Chunks);
        var first = stream.FanslyArt(frames);
        Assert.That(first, Is.Not.Null);
        await Upload(stream, 4 * StreamedEmotes.Chunks);
        Assert.That(stream.HasMotion, Is.True);
        var next = new[] { EmoteSource.FromFrame(Frame(2)) };
        stream.FanslyArt(next);
        await Upload(stream, 4 * StreamedEmotes.Chunks);
        Assert.That(stream.HasMotion, Is.False);
        Assert.That(stream.FanslyArt(next), Is.Not.Null);
        Assert.That(stream.FanslyArt(frames), Is.EqualTo(first));
    }
}

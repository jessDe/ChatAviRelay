using NUnit.Framework;

namespace ChatAvi;

// Exercise the shipped resources through Core. These tests run without WinUI,
// a network connection, or an active VRChat session.
internal sealed class RelayIntegrationTests
{
    [Test]
    public void EmbeddedCatalogAndFontCanLayOutAnOfflinePost()
    {
        var artwork = ChatArtwork.Current;
        Assert.That(artwork.Channels, Is.Not.Empty);
        Assert.That(artwork.PickerEmotes(artwork.Channels[0]), Is.Not.Empty);
        var post = new ChatMessage("Alex", new string('W', 48), "", "");
        var rows = FeedLayout.Wrap(post).ToArray();
        Assert.That(rows, Has.Length.GreaterThan(1));
        Assert.That(rows.Skip(1).All(row => row.IsContinuation), Is.True);
    }

    [TestCase("ChatIcons.png")]
    [TestCase("ChatFrames.png")]
    [TestCase("ChatExtraFrames.png")]
    [TestCase("DrawingSymbols.png")]
    [TestCase("FeedAtlas.png")]
    [TestCase("ThemeType.png")]
    [TestCase("TrainMotion.png")]
    public void PreviewAssetsHavePngHeaders(string name)
    {
        using var stream = RelayResources.Open(name);
        byte[] signature = new byte[8];
        stream.ReadExactly(signature);
        Assert.That(signature, Is.EqualTo(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
    }

    [Test]
    public void TwitchEventReaderAndEmoteMasksAreIncluded()
    {
        Assert.That(RelayResources.ReadText("Sources.ViewerEvents.js"), Does.Contain("poll").IgnoreCase);
        Assert.That(RelayResources.ReadText("HqEmoteMasks"), Does.Contain("0x"));
    }
}

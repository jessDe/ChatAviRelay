using NUnit.Framework;

namespace ChatAvi;

internal sealed class RelaySettingsTests
{
    private RelaySettingsStore store = null!;

    [SetUp]
    public void SetUp() => store = new RelaySettingsStore(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

    [TearDown]
    public void TearDown()
    {
        File.Delete(store.FilePath);
        File.Delete(store.FilePath + ".tmp");
    }

    [TestCase("""{"Channel":"#Puck","SecondChannel":"TaleTrap"}""")]
    [TestCase("""{"Channel":"puck","AdditionalChannels":["PUCK","TaleTrap",null,"bad login"]}""")]
    public void LegacyGroupsAreNormalizedInOrder(string json)
    {
        File.WriteAllText(store.FilePath, json);
        var settings = store.Load()!;
        Assert.That(settings.TwitchRooms(), Is.EqualTo(new[] { "puck", "taletrap" }));
        Assert.That(settings.OscAddress, Is.EqualTo("127.0.0.1"));
        Assert.That(settings.OscPort, Is.EqualTo(9000));
        Assert.That(settings.BannedWords, Is.Empty);
        Assert.That(settings.ViewerEvents, Is.True);
        Assert.That(settings.AutoConnect, Is.True);
        Assert.That(settings.PreviewSize, Is.EqualTo(default(PreviewSize)));
        Assert.That(settings.StreamQuality, Is.EqualTo(EmoteStreaming.Standard));
    }

    [Test]
    public void PreviewRemembersBothOrientationsAcrossResizesAndRestarts()
    {
        var size = new PreviewSize(510, 270);
        store.Save(new RelaySettings { PreviewSize = size }, []);
        var restored = store.Load()!.PreviewSize;
        Assert.That(restored.Resolve(750, 650), Is.EqualTo(370));
        Assert.That(restored.Resolve(1100, 650), Is.EqualTo(510));
        Assert.That(restored.Resolve(600, 700), Is.EqualTo(270));
        Assert.That(restored.WithSize(true, null), Is.EqualTo(new PreviewSize(510, null)));
        Assert.That(restored.WithSize(false, null), Is.EqualTo(new PreviewSize(null, 270)));
    }

    [Test]
    public void PreviewDefaultsAndLimitsKeepBothPanesUsable()
    {
        Assert.That(default(PreviewSize).Resolve(1080, 680), Is.EqualTo(360));
        Assert.That(default(PreviewSize).Resolve(680, 680), Is.EqualTo(280));
        var tooSmall = new PreviewSize(-1, -1);
        var tooLarge = new PreviewSize(5000, 5000);
        Assert.That(tooSmall.Resolve(714, 720), Is.EqualTo(242));
        Assert.That(tooSmall.Resolve(713, 720), Is.EqualTo(154));
        Assert.That(tooLarge.Resolve(713, 720), Is.EqualTo(500));
        Assert.That(tooLarge.Resolve(713, 180), Is.InRange(1, 179));
    }

    [Test]
    public void ManualStartupKeepsDiscoveryAndSavedRooms()
    {
        var settings = new RelaySettings { AutoConnect = false, Channels = [], Lobby = new(Enabled: true),
            EnabledModules = ["Twitch", "Kick"], LiveSources = ["Kick:example"], SubscriptionAlerts = false };
        store.Save(settings, []);
        var restored = store.Load()!;
        Assert.That(restored.AutoConnect, Is.False);
        Assert.That(restored.Lobby, Is.EqualTo(settings.Lobby));
        Assert.That(restored.TwitchRooms(), Is.Empty);
        Assert.That(restored.LiveSources, Is.EqualTo(settings.LiveSources));
        Assert.That(restored.SubscriptionAlerts, Is.False);
    }

    [Test]
    public void LegacyProfileStartsWithOnlyTwitchAndKeepsOtherRooms()
    {
        File.WriteAllText(store.FilePath, """{"Channels":["puck"],"LiveSources":["Kick:example"]}""");
        var settings = store.Load()!;
        var modules = new ChatModules(settings.EnabledModules);
        Assert.That(modules.Names, Is.EqualTo(new[] { "Twitch" }));
        Assert.That(modules.IsEnabled(ChatProviders.Kick), Is.False);
        Assert.That(settings.LiveSources, Is.EqualTo(new[] { "Kick:example" }));
    }

    [Test]
    public void TurningEverythingOffSurvivesRestartAndBlocksDiscovery()
    {
        var modules = new ChatModules();
        Assert.That(modules.Twitch, Is.True);
        Assert.That(modules.SetEnabled(ChatProviders.Twitch, false), Is.True);
        store.Save(new RelaySettings
        {
            EnabledModules = modules.Names,
            Channels = ["puck"],
            LiveSources = ["Kick:example", "YouTube:@sample"]
        }, []);
        var settings = store.Load()!;
        var restored = new ChatModules(settings.EnabledModules);
        Assert.That(restored.Names, Is.Empty);
        Assert.That(restored.CanConnectTwitch(settings.TwitchRooms().Count(), true), Is.False);
        Assert.That(settings.LiveSources, Has.Length.EqualTo(2));
        Assert.That(settings.TwitchRooms(), Is.EqualTo(new[] { "puck" }));
    }

    [Test]
    public void ModuleSelectionUsesRegistryNamesAndKeepsPlatformsIndependent()
    {
        var modules = new ChatModules(["kick", "Kick", "Unknown", "YouTube"]);
        Assert.That(modules.SetEnabled(ChatProviders.Kick, true), Is.False);
        Assert.That(modules.Names, Is.EqualTo(new[] { "YouTube", "Kick" }));
        modules.SetEnabled(ChatProviders.Kick, false);
        modules.SetEnabled(ChatProviders.Twitch, true);
        Assert.That(modules.Names, Is.EqualTo(new[] { "Twitch", "YouTube" }));
        Assert.That(modules.CanConnectTwitch(0, false), Is.False);
        Assert.That(modules.CanConnectTwitch(0, true), Is.True);
        Assert.That(modules.CanConnectTwitch(1, false), Is.True);
    }

    [Test]
    public void EmptyTwitchGroupStaysEmptyWithOfflineArtwork()
    {
        var settings = new RelaySettings
        {
            Channel = "puck",
            Channels = [],
            LiveSources = ["Kick:example", "YouTube:@sample"],
            OscAddress = "192.168.1.23",
            OscPort = 9010,
            BannedWords = "spoiler, spam link\nsecond line",
            SliderPort = 0,
            Theme = ChatTheme.Nameplates,
            StreamQuality = EmoteStreaming.Off,
            SubscriptionAlerts = false,
            Alerts = new AlertSettings(Bits: AlertOutput.Particles)
        };
        store.Save(settings, []);
        var loaded = store.Load()!;
        Assert.That(loaded.TwitchRooms(), Is.Empty);
        Assert.That(loaded.ChannelHistory(), Is.EqualTo(new[] { "puck" }));
        Assert.That(loaded.LiveSources, Is.EqualTo(settings.LiveSources));
        Assert.That(loaded.OscAddress, Is.EqualTo("192.168.1.23"));
        Assert.That(loaded.OscPort, Is.EqualTo(9010));
        Assert.That(loaded.BannedWords, Is.EqualTo(settings.BannedWords));
        Assert.That(loaded.SliderPort, Is.Zero);
        Assert.That(loaded.Theme, Is.EqualTo(settings.Theme));
        Assert.That(loaded.StreamQuality, Is.EqualTo(EmoteStreaming.Off));
        Assert.That(loaded.SubscriptionAlerts, Is.False);
        Assert.That(loaded.Alerts, Is.EqualTo(settings.Alerts));
    }

    [Test]
    public void TwoWindowsMergeHistoryWithoutCombiningTheirActiveRooms()
    {
        var other = new RelaySettingsStore(store.FilePath);
        store.Save(new RelaySettings { Channel = "puck", Channels = ["puck"] }, ["puck"]);
        var stale = store.Load()!;
        other.Save(stale with { Channels = ["taletrap"] }, ["taletrap"]);
        store.Save(stale, ["shrimpyshrimp0"]);

        var saved = other.Load()!;
        Assert.That(saved.TwitchRooms(), Is.EqualTo(new[] { "puck" }));
        Assert.That(saved.RecentChannels, Is.EqualTo(new[] { "shrimpyshrimp0", "taletrap", "puck" }));
        Assert.That(File.Exists(store.FilePath + ".tmp"), Is.False);
    }

    [Test]
    public void RetiredLightModeIsIgnoredWithoutChangingTheSelectedTheme()
    {
        File.WriteAllText(store.FilePath, """{"Theme":3,"LightMode":true}""");
        var settings = store.Load()!;
        Assert.That(settings.Theme, Is.EqualTo(ChatTheme.Pixel));
        store.Save(settings, []);
        Assert.That(File.ReadAllText(store.FilePath), Does.Not.Contain("LightMode"));
    }

    [Test]
    public void MissingOrIncompleteSettingsAllowStartup()
    {
        Assert.That(store.Load(), Is.Null);
        File.WriteAllText(store.FilePath, "{");
        Assert.That(store.Load(), Is.Null);
    }
}

using NUnit.Framework;

namespace ChatAvi;

internal sealed class StorageTests
{
    private DirectoryInfo _folder = null!;
    private RelayPaths _paths = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("ChatAviTests-");
        _paths = new RelayPaths(Path.Combine(_folder.FullName, "relay.json"));
    }

    [TearDown]
    public void TearDown() => _folder.Delete(recursive: true);

    [Test]
    public void ExistingProfileLayoutIsPreserved()
    {
        Assert.That(_paths.TwitchDirectory, Is.EqualTo(Path.Combine(_folder.FullName, "Twitch")));
        Assert.That(_paths.EmoteTiles, Is.EqualTo(Path.Combine(_folder.FullName, "EmoteTiles-v1")));
        Assert.That(_paths.ViewerPages, Is.EqualTo(Path.Combine(_folder.FullName, "ViewerPages")));
        Assert.That(_paths.ChatPages(ChatProviders.Kick), Is.EqualTo(Path.Combine(_folder.FullName, "ChatPages", "Kick")));
        Assert.That(_paths.ChatPages(ChatProviders.YouTube), Is.Not.EqualTo(_paths.ChatPages(ChatProviders.Kick)));
    }

    [Test]
    public async Task ExportedFanslyExtensionSharesOnlyThePairedChat()
    {
        FanslyTabSource.ExportExtension(_paths.FanslyExtension);
        var start = new System.Diagnostics.ProcessStartInfo("node")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _paths.FanslyExtension
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MockFansly.js"));
        using var node = System.Diagnostics.Process.Start(start)!;
        await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(node.ExitCode, Is.Zero);
    }

    [Test]
    public void AbandonedWriteCannotDamageAnotherWritersSnapshot()
    {
        string path = _paths.SettingsFile;
        File.WriteAllText(path, "old");
        using (var abandoned = new PendingFile(path))
        using (var winner = new PendingFile(path))
        {
            File.WriteAllText(abandoned.TemporaryPath, "incomplete");
            File.WriteAllText(winner.TemporaryPath, "new");
            Assert.That(File.ReadAllText(path), Is.EqualTo("old"));
            winner.Commit();
        }
        Assert.That(File.ReadAllText(path), Is.EqualTo("new"));
        Assert.That(_folder.GetFiles("*.tmp"), Is.Empty);
    }

    [Test]
    public async Task SignInCanBeRestoredAndForgottenInAnIsolatedProfile()
    {
        var store = new TwitchSignInStore(_paths, "test-client");
        using (await store.Lock(CancellationToken.None))
            store.Save("fake-access-token", "fake-refresh-token");

        var reopened = new TwitchSignInStore(_paths, "test-client");
        Assert.That(reopened.Load(), Is.EqualTo(("fake-access-token", "fake-refresh-token")));
        Assert.That(new TwitchSignInStore(_paths, "other-client").Exists, Is.False);
        reopened.Forget();
        Assert.That(store.Exists, Is.False);
    }

    [Test]
    public async Task StandardAndHighQualityTilesUseSeparateVersionedFiles()
    {
        var normal = new EmoteTileCache(_paths.EmoteTiles, "twitch", "1", false);
        var high = new EmoteTileCache(_paths.EmoteTiles, "twitch", "1", true);
        byte[] small = new byte[StreamTile.Length];
        byte[] large = new byte[HighQualityTile.Length];
        for (int q = 0; q < 4; q++) large[q * StreamTile.Length] = (byte)(240 + q);

        await normal.SaveAsync(small, default);
        await high.SaveAsync(large, default);
        Assert.That(File.ReadAllBytes(normal.FilePath)[0], Is.EqualTo(2));
        Assert.That(File.ReadAllBytes(high.FilePath)[0], Is.EqualTo(3));
        Assert.That((await normal.LoadAsync(default)).Current, Is.EqualTo(small));
        Assert.That((await high.LoadAsync(default)).Current, Is.EqualTo(large));

        File.WriteAllBytes(normal.FilePath, small);
        var fallback = await normal.LoadAsync(default);
        Assert.That(fallback.Current, Is.Null);
        Assert.That(fallback.Legacy, Is.EqualTo(small));
        File.WriteAllBytes(high.FilePath, [3, 255]);
        Assert.That((await high.LoadAsync(default)).Current, Is.Null);
    }
}

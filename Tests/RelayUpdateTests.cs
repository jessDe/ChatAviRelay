using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using NUnit.Framework;

namespace ChatAvi;

internal sealed class RelayUpdateTests
{
    private static readonly RelayRelease Current = new("example/ChatAvi", new Version(10, 1));
    private readonly string archive = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly string pending = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    [TearDown]
    public void CleanUp()
    {
        File.Delete(archive);
        File.Delete(pending);
    }

    [Test]
    public void UnstampedAssemblyDoesNotEnableUpdates() => Assert.That(RelayRelease.FromAssembly(typeof(RelayUpdateTests).Assembly), Is.Null);

    [TestCase("owner/..", "1.1")]
    [TestCase("owner/repo?test", "1.1")]
    [TestCase("owner/repo", "01.1")]
    [TestCase("owner/repo", "0.1")]
    [TestCase("owner/repo", "1.2.3")]
    [TestCase("owner/repo", "1.2/other")]
    public void InvalidIdentityIsRejected(string repo, string build) =>
        Assert.That(RelayRelease.Parse(repo, build), Is.Null);

    [TestCase("relay-9.9", false, false)]
    [TestCase("relay-10.1", false, false)]
    [TestCase("relay-10.2", true, false)]
    [TestCase("relay-11.1", false, true)]
    [TestCase("other-11.1", false, false)]
    public async Task IgnoresIneligibleReleases(string tag, bool draft, bool prerelease)
    {
        using var http = new HttpClient(new Stub(Current.Latest, JsonContent.Create(new { tag_name = tag, draft, prerelease })));
        Assert.That(await new RelayUpdater(http).CheckAsync(Current, pending, default), Is.Null);
    }

    [Test]
    public void NewerReleaseMustHaveDigest()
    {
        var assets = new[] { new { name = RelayRelease.AssetName, size = 10 } };
        using var http = new HttpClient(new Stub(Current.Latest, JsonContent.Create(new { tag_name = "relay-10.2", assets })));
        Assert.ThrowsAsync<InvalidDataException>(() => new RelayUpdater(http).CheckAsync(Current, pending, default));
    }

    [TestCase(0, true)]
    [TestCase(0, false)]
    [TestCase(-1, true)]
    [TestCase(1, true)]
    public async Task DownloadRequiresExactSizeAndHash(int extra, bool validDigest)
    {
        byte[] bytes = [1, 2, 3];
        string hash = validDigest ? Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() : new string('0', 64);
        using var http = new HttpClient(new Stub(Current.Download, new ByteArrayContent(bytes)));
        Task Download() => new RelayUpdater(http).DownloadAsync(Current.Download, pending, bytes.Length + extra, hash, default);
        if (!validDigest || extra != 0)
        {
            Assert.ThrowsAsync<InvalidDataException>(Download);
            return;
        }
        await Download();
        Assert.That(File.ReadAllBytes(pending), Is.EqualTo(bytes));
    }

    [TestCase("../ChatAvi Relay.exe", false)]
    [TestCase("other.exe", false)]
    [TestCase("ChatAvi Relay.exe", true)]
    [TestCase("ChatAvi Relay.exe", false)]
    public async Task ExtractsOnlyTheSingleExpectedExecutable(string name, bool extra)
    {
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
        {
            using (var stream = zip.CreateEntry(name).Open()) stream.WriteByte(42);
            if (extra) zip.CreateEntry("extra.txt");
        }
        if (extra || name != RelayRelease.ExecutableName)
        {
            Assert.ThrowsAsync<InvalidDataException>(() => RelayUpdater.ExtractAsync(archive, pending, default));
            Assert.That(File.Exists(pending), Is.False);
            return;
        }
        await RelayUpdater.ExtractAsync(archive, pending, default);
        Assert.That(File.ReadAllBytes(pending), Is.EqualTo(new byte[] { 42 }));
    }

    private sealed class Stub(Uri expected, HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Assert.That(request.RequestUri, Is.EqualTo(expected));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatAvi;

internal sealed class RelayUpdater(HttpClient http)
{
    private const int MaxBytes = 300 * 1024 * 1024;
    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        bool Draft, bool Prerelease, Asset[]? Assets);
    private sealed record Asset(string Name, long Size, string? Digest);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<Version?> CheckAsync(RelayRelease current, string executable, CancellationToken stop)
    {
        using var response = await http.GetAsync(current.Latest, stop);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var release = JsonSerializer.Deserialize<Release>(await response.Content.ReadAsStringAsync(stop), Json);
        if (release is not { Draft: false, Prerelease: false, Tag: { } tag } ||
            !tag.StartsWith("relay-", StringComparison.Ordinal)) return null;

        var next = RelayRelease.Parse(current.Repository, tag["relay-".Length..]);
        if (next == null || next.Build <= current.Build) return null;
        var asset = release.Assets?.FirstOrDefault(a => a?.Name == RelayRelease.AssetName);
        if (asset == null || asset.Size is <= 0 or > MaxBytes ||
            asset.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidDataException("Release is missing the expected package or SHA-256 digest.");

        // Resolve the URL from the embedded repository and validated tag. Never
        // run a command or follow an arbitrary asset URL from the release body.
        string staging = executable + "." + Guid.NewGuid().ToString("N");
        string archive = staging + ".zip.tmp";
        string pending = staging + ".exe.tmp";
        using var lease = new FileStream(executable + ".update.lock", FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        if (!MatchesBuild(executable, current)) return null;
        try
        {
            await DownloadAsync(next.Download, archive, asset.Size, digest[7..], stop);
            await ExtractAsync(archive, pending, stop);
            if (!MatchesBuild(pending, next))
                throw new InvalidDataException("The packaged relay version does not match the release.");

            stop.ThrowIfCancellationRequested();
            // The folder may have been rebuilt locally during the download.
            if (!MatchesBuild(executable, current)) return null;
            File.Replace(pending, executable, executable + ".previous");
            return next.Build;
        }
        finally
        {
            File.Delete(archive);
            File.Delete(pending);
        }
    }

    private static bool MatchesBuild(string path, RelayRelease release) =>
        FileVersionInfo.GetVersionInfo(path).ProductVersion == release.ProductVersion;

    internal async Task DownloadAsync(Uri url, string archive, long size, string digest, CancellationToken stop)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stop);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(stop);
        await using var file = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await CopyExactlyAsync(source, file, size, stop);
        file.Position = 0;
        var hash = await SHA256.HashDataAsync(file, stop);
        if (!Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Release checksum mismatch.");
    }

    internal static async Task ExtractAsync(string archive, string pending, CancellationToken stop)
    {
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count != 1 || zip.Entries[0].FullName != RelayRelease.ExecutableName ||
            zip.Entries[0].Length is <= 0 or > MaxBytes)
            throw new InvalidDataException("Unexpected relay archive contents.");

        // Always write to our own sibling path. No ZIP entry controls the destination.
        await using var source = zip.Entries[0].Open();
        await using var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            81920, FileOptions.Asynchronous);
        await CopyExactlyAsync(source, output, zip.Entries[0].Length, stop);
    }

    private static async Task CopyExactlyAsync(Stream source, Stream output, long remaining, CancellationToken stop)
    {
        var buffer = new byte[81920];
        while (remaining > 0)
        {
            int length = (int)Math.Min(buffer.Length, remaining);
            int read = await source.ReadAsync(buffer.AsMemory(0, length), stop);
            if (read == 0) throw new InvalidDataException("Incomplete relay download.");
            await output.WriteAsync(buffer.AsMemory(0, read), stop);
            remaining -= read;
        }
        if (await source.ReadAsync(buffer.AsMemory(0, 1), stop) != 0)
            throw new InvalidDataException("Relay download exceeded its declared size.");
    }
}

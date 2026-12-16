using System.Security.Cryptography;
using System.Text;

namespace ChatAvi;

/// <summary>One encoded tile. A missing or unwritable cache must never prevent live artwork.</summary>
internal sealed class EmoteTileCache
{
    private const int MaxFiles = 1024;
    private readonly string _directory;
    private readonly bool _high;
    private byte Version => _high ? (byte)3 : (byte)2;
    internal string FilePath { get; }

    internal EmoteTileCache(string directory, string provider, string id, bool high)
    {
        _directory = directory;
        _high = high;
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(provider + "/" + id)));
        FilePath = Path.Combine(directory, key + (high ? ".hq.tile" : ".tile"));
    }

    internal async Task<(byte[]? Current, byte[]? Legacy)> LoadAsync(CancellationToken cancel)
    {
        try
        {
            byte[] saved = await File.ReadAllBytesAsync(FilePath, cancel);
            int length = _high ? HighQualityTile.Length : StreamTile.Length;
            if (saved.Length == length + 1 && saved[0] == Version)
            {
                byte[] tile = saved[1..];
                if (_high ? HighQualityTile.Valid(tile) : StreamTile.Valid(tile)) return (tile, null);
            }

            // Unversioned tiles are only a fallback if refreshing the image fails.
            if (!_high && saved.Length == length && saved[0] == 0 && StreamTile.Valid(saved))
                return (null, saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (null, null);
    }

    internal async Task SaveAsync(byte[] pixels, CancellationToken cancel)
    {
        try
        {
            var directory = Directory.CreateDirectory(_directory);
            using var pending = new PendingFile(FilePath);
            await File.WriteAllBytesAsync(pending.TemporaryPath, [Version, .. pixels], cancel);
            pending.Commit();

            var newestFirst = directory.EnumerateFiles("*.tile").OrderByDescending(file => file.LastWriteTimeUtc);
            foreach (var old in newestFirst.Skip(MaxFiles)) old.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

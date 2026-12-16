using System.Text.Json;

namespace ChatAvi;

internal sealed class RelaySettingsStore(string fileName)
{
    public string FilePath { get; } = Path.GetFullPath(fileName);

    public RelaySettings? Load()
    {
        if (!File.Exists(FilePath)) return null;

        // A concurrent save can replace the file while this reader finishes
        // deserializing its snapshot. The reader always sees one complete version.
        using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try { return JsonSerializer.Deserialize<RelaySettings>(file); }
        catch (JsonException) { return null; }
    }

    public string[] Save(RelaySettings settings, IEnumerable<string> pendingHistory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using var mutex = new Mutex(false, @"Local\ChatAvi.RelaySettings");
        Acquire(mutex);
        try
        {
            // Read inside the lock. A second window may have added channels
            // since this window loaded. Only history is shared between groups.
            var recent = MergeHistory(settings, pendingHistory, Load());
            using var pending = new PendingFile(FilePath);
            File.WriteAllText(pending.TemporaryPath, JsonSerializer.Serialize(settings with { RecentChannels = recent }));
            pending.Commit();
            return recent;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static string[] MergeHistory(RelaySettings settings, IEnumerable<string> pending, RelaySettings? saved) =>
        pending.Concat(saved?.ChannelHistory() ?? [])
            .Concat(settings.RecentChannels ?? [])
            .Concat(settings.TwitchRooms())
            .Append(settings.Channel)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static void Acquire(Mutex mutex)
    {
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
                throw new IOException("Relay settings are busy.");
        }
        catch (AbandonedMutexException)
        {
            // We own the abandoned mutex. Only committed snapshots are read.
        }
    }
}

namespace ChatAvi;

/// <summary>Stage writes beside the destination so readers only see complete versions.</summary>
internal sealed class PendingFile(string destination) : IDisposable
{
    // Parallel emote downloads and multiple windows must never share a staging file.
    internal string TemporaryPath { get; } = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
    private bool _committed;

    internal void Commit(string? backupPath = null)
    {
        if (backupPath == null)
            File.Move(TemporaryPath, destination, overwrite: true);
        else if (File.Exists(destination))
            File.Replace(TemporaryPath, destination, backupPath);
        else
            File.Move(TemporaryPath, destination);
        _committed = true;
    }

    public void Dispose()
    {
        if (!_committed) File.Delete(TemporaryPath);
    }
}

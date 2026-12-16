using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ChatAvi;

internal sealed class TwitchSignInStore : ITwitchSignInStore
{
    private readonly byte[] clientKey;
    private readonly string directory, path;

    public TwitchSignInStore(RelayPaths paths, string clientId)
    {
        directory = paths.TwitchDirectory;
        clientKey = SHA256.HashData(Encoding.UTF8.GetBytes(clientId));
        path = Path.Combine(directory, Convert.ToHexString(clientKey) + ".bin");
    }

    public bool Exists => File.Exists(path);

    private FileStream OpenLock()
    {
        Directory.CreateDirectory(directory);
        return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public async Task<IDisposable> Lock(CancellationToken stop)
    {
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            try { return OpenLock(); }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32)
            {
                await Task.Delay(200, stop);
            }
        }
    }

    public (string Access, string Refresh)? Load()
    {
        byte[] ciphertext;
        try { ciphertext = File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        try
        {
            var bytes = ProtectedData.Unprotect(ciphertext, clientKey, DataProtectionScope.CurrentUser);
            try
            {
                var tokens = JsonSerializer.Deserialize<string[]>(bytes);
                if (tokens?.Length == 2 && !string.IsNullOrEmpty(tokens[0]) && !string.IsNullOrEmpty(tokens[1]))
                    return (tokens[0], tokens[1]);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (CryptographicException) { }
        catch (JsonException) { }
        return null;
    }

    public void Save(string access, string refresh)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new[] { access, refresh });
        try
        {
            var encrypted = ProtectedData.Protect(bytes, clientKey, DataProtectionScope.CurrentUser);
            using var pending = new PendingFile(path);
            using (var file = new FileStream(pending.TemporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(true);
            }
            pending.Commit();
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Clear()
    {
        File.Delete(path + ".tmp"); // Previous releases used a fixed staging name.
        File.Delete(path);
    }

    public void Forget()
    {
        using var lease = OpenLock();
        Clear();
    }
}

using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ChatAvi;

internal sealed class VrcxBridge
{
    private const string Marker = "// ChatAvi VRCX bridge v1";
    private const string KeyPrefix = "const keyText = \"";
    private const string Protocol = "ChatAvi.Lobby.v1";
    private static readonly string ScriptPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VRCX", "custom.js");
    private readonly string path;
    private readonly string pipeName;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal VrcxBridge(string? file = null, string? pipe = null)
    {
        path = file ?? ScriptPath;
        pipeName = pipe ?? "vrcx-ipc-" + Environment.UserName.Sum(c => (int)c);
    }

    private static string Script(string key) =>
        "\r\n" + RelayResources.ReadText("VrcxBridge.js").Replace("__CHATAVI_KEY__", key);

    private string ReadScript() => File.Exists(path) ? Utf8.GetString(File.ReadAllBytes(path)) : "";

    private static string? ReadKey(string script)
    {
        int start = script.IndexOf(Marker, StringComparison.Ordinal);
        if (start < 0) return null;
        int at = script.IndexOf(KeyPrefix, start, StringComparison.Ordinal);
        if (at >= 0 && script.Length >= at + KeyPrefix.Length + 44)
        {
            string key = script.Substring(at + KeyPrefix.Length, 44);
            if (Convert.TryFromBase64String(key, stackalloc byte[32], out int count) && count == 32)
                return key;
        }
        throw new InvalidDataException("Check the ChatAvi block in VRCX custom.js.");
    }

    internal bool Installed => ReadKey(ReadScript()) != null;

    private const string EndMarker = "// End ChatAvi VRCX bridge";
    // Only migrate known, unedited templates. Hashes use LF endings and the key placeholder.
    private const string LegacyHash = "10CD584D1928A8C4AC92632C71B6BC3DBDBDAE38B6B6BF75994B4828010593A9";
    private const string TextBadgeHash = "9BDF522BEE6442EE3FF9287B79CAE6737C5BFBAF08522AC8DC76B558A5DD0984";

    private static (int Start, int Length, bool NeedsUpdate, bool TwitchOnly) Locate(string script, string key)
    {
        int start = script.IndexOf(Marker, StringComparison.Ordinal);
        int end = script.IndexOf(EndMarker, start, StringComparison.Ordinal);
        if (end < 0 || script.LastIndexOf(Marker, StringComparison.Ordinal) != start)
            throw new InvalidDataException("Check the ChatAvi block in VRCX custom.js.");
        end += EndMarker.Length;
        string template = script[start..end].Replace(key, "__CHATAVI_KEY__").ReplaceLineEndings("\n");
        var hash = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(template)));
        bool update = hash is LegacyHash or TextBadgeHash;
        if (!update && template != RelayResources.ReadText("VrcxBridge.js").Trim().ReplaceLineEndings("\n"))
            throw new InvalidDataException("The bridge was edited. Check its marked block in custom.js manually.");
        if (start >= 2 && script[(start - 2)..start] == "\r\n") start -= 2;
        else if (start > 0 && script[start - 1] == '\n') start--;
        if (end < script.Length && script[end] == '\r') end++;
        if (end < script.Length && script[end] == '\n') end++;
        return (start, end - start, update, hash == LegacyHash);
    }

    internal bool NeedsUpdate
    {
        get
        {
            string script = ReadScript();
            return ReadKey(script) is { } key && Locate(script, key).NeedsUpdate;
        }
    }

    internal bool TwitchOnly
    {
        get
        {
            string script = ReadScript();
            return ReadKey(script) is { } key && Locate(script, key).TwitchOnly;
        }
    }

    internal void SetInstalled(bool enabled)
    {
        string directory = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Start VRCX once before installing the bridge.");
        string original = ReadScript();
        string updated;
        if (ReadKey(original) is { } key)
        {
            var block = Locate(original, key);
            if (enabled && !block.NeedsUpdate) return;
            updated = original.Remove(block.Start, block.Length);
            if (enabled) updated = updated.Insert(block.Start, Script(key));
        }
        else
        {
            if (!enabled) return;
            updated = original + Script(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        }
        using var pending = new PendingFile(path);
        File.WriteAllText(pending.TemporaryPath, updated, Utf8);
        if (original != ReadScript()) throw new IOException("VRCX custom.js changed. Try again.");
        pending.Commit(path + ".chatavi-" + Guid.NewGuid().ToString("N") + ".bak");
    }

    internal sealed record Snapshot(string State, int Players = 0, int Loaded = 0, string[]? Channels = null,
        string[]? Pages = null, int NoteChannels = 0, string? BadgeToken = null,
        string[]? SidebarChannels = null, string[]? SidebarPages = null);
    // Direct links already have a platform in VRCX. Only send the live platform
    // names for each matched profile page, never the resolved channel addresses.
    internal sealed record LiveLabels(string Token, int[] Channels, int[] Pages, string[][]? PagePlatforms = null);
    private sealed record Packet(string Type, string MsgType, string Data);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private NamedPipeClientStream OpenPipe() => new(".", pipeName, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, System.Security.Principal.TokenImpersonationLevel.Identification);

    internal async Task SendLabels(LiveLabels labels, CancellationToken stop)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(750);
            using var pipe = OpenPipe();
            await pipe.ConnectAsync(500, timeout.Token).ConfigureAwait(false);
            var message = new { Type = "ChatAvi.Live.v1", labels.Token, labels.Channels, labels.Pages, labels.PagePlatforms };
            await pipe.WriteAsync(Utf8.GetBytes(JsonSerializer.Serialize(message) + "\0"), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            // VRCX may have exited after sending the roster. Labels are refreshed on the next scan.
        }
    }

    internal async Task<Snapshot> ReadLobby(CancellationToken stop, bool checkNotes = false, bool sidebar = false,
        string[]? platforms = null)
    {
        string? key = ReadKey(ReadScript());
        if (key == null) return new("missing");
        using var pipe = OpenPipe();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(3500);
        try
        {
            await pipe.ConnectAsync(1000, timeout.Token).ConfigureAwait(false);
            string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            var fields = new Dictionary<string, object> { ["Type"] = Protocol, ["Nonce"] = nonce };
            if (checkNotes) fields["Notes"] = true;
            if (sidebar) fields["Sidebar"] = true;
            if (platforms is { Length: > 0 } and not ["Twitch"]) fields["Platforms"] = string.Join(",", platforms);
            string request = JsonSerializer.Serialize(fields);
            await pipe.WriteAsync(Utf8.GetBytes(request + "\0"), timeout.Token).ConfigureAwait(false);
            return await ReadResponse(pipe, Convert.FromBase64String(key), nonce, timeout.Token).ConfigureAwait(false);
        }
        catch (TimeoutException) { return new("disconnected"); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return new("restart"); }
    }

    // VRCX uses NUL-delimited JSON on a byte stream. One read may span several messages.
    internal static async Task<Snapshot> ReadResponse(Stream stream, byte[] key, string nonce, CancellationToken stop)
    {
        byte[] buffer = new byte[8192];
        using var frame = new MemoryStream();
        while (true)
        {
            int count = await stream.ReadAsync(buffer, stop).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException();
            int start = 0;
            while (start < count)
            {
                int end = Array.IndexOf(buffer, (byte)0, start, count - start);
                frame.Write(buffer, start, (end < 0 ? count : end) - start);
                if (frame.Length > 1024 * 1024) throw new InvalidDataException("Invalid VRCX message.");
                if (end < 0) break;
                start = end + 1;
                Packet? packet = null;
                try { packet = JsonSerializer.Deserialize<Packet>(frame.GetBuffer().AsSpan(0, (int)frame.Length)); }
                catch (JsonException) { /* Unrelated IPC message. */ }
                frame.SetLength(0);
                if (packet is not { Type: "VrcxMessage", MsgType: Protocol, Data: not null } ||
                    !packet.Data.StartsWith(nonce + ".", StringComparison.Ordinal)) continue;
                byte[] blob = Convert.FromBase64String(packet.Data[(nonce.Length + 1)..]);
                if (blob.Length is < 28 or > 393216) throw new InvalidDataException("Invalid VRCX snapshot.");
                byte[] plain = new byte[blob.Length - 28];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(12, plain.Length), blob.AsSpan(blob.Length - 16),
                    plain, Utf8.GetBytes(nonce));
                return JsonSerializer.Deserialize<Snapshot>(plain, Json) ?? throw new InvalidDataException();
            }
        }
    }
}

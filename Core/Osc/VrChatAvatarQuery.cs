using System.Text.Json;

namespace ChatAvi;

internal readonly record struct AvatarQueryResult(AvatarKind Kind, bool? HasPicker);

// OSC change events are not replayed for applications started after VRChat.
// Query only the local service advertised by VRChat, never a remote URL.
internal static class VrChatAvatarQuery
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(1), MaxResponseContentBufferSize = 32768 };

    internal static async Task<AvatarQueryResult> Read(int port, int oscPort, HttpClient? client = null)
    {
        if (port is < 1 or > 65535) return default;
        client ??= Client;
        string root = $"http://127.0.0.1:{port}/";
        try
        {
            using var host = JsonDocument.Parse(await client.GetByteArrayAsync(root + "?HOST_INFO").ConfigureAwait(false));
            var info = host.RootElement;
            if (!info.TryGetProperty("NAME", out var name) || name.GetString()?.StartsWith("VRChat-Client", StringComparison.Ordinal) != true
                || !info.TryGetProperty("OSC_PORT", out var udp) || !udp.TryGetInt32(out int active) || active != oscPort)
                return default;

            using var node = JsonDocument.Parse(await client.GetByteArrayAsync(root + "avatar/change").ConfigureAwait(false));
            var kind = node.RootElement.TryGetProperty("VALUE", out var values) && values.GetArrayLength() > 0
                ? ChatAvatars.Identify(values[0].GetString()) : AvatarKind.Unknown;
            if (kind == AvatarKind.Unknown) return default;
            // Old and updated uploads share a blueprint. Check the actual parameter
            // rather than inferring support from the name or cached OSC profile.
            return new(kind, await HasPicker(client, root).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return default;
        }
    }

    private static async Task<bool?> HasPicker(HttpClient client, string root)
    {
        const string path = "avatar/parameters/ChatAvi_Picker";
        try
        {
            using var response = await client.GetAsync(root + path).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return false;
            if (!response.IsSuccessStatusCode) return null;
            using var node = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            if (!node.RootElement.TryGetProperty("FULL_PATH", out var fullPath) || fullPath.GetString() != "/" + path ||
                !node.RootElement.TryGetProperty("TYPE", out var type)) return null;
            return type.GetString() == "i";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            // A failed optional probe should not invalidate the avatar identity.
            return null;
        }
    }
}

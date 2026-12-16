namespace ChatAvi;

/// <summary>Locations shared by the relay's stores. Keep names stable across upgrades.</summary>
internal sealed class RelayPaths(string settingsFile)
{
    internal static RelayPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatAvi", "relay.json"));

    internal string SettingsFile { get; } = Path.GetFullPath(settingsFile);
    private string Root => Path.GetDirectoryName(SettingsFile)!;
    internal string TwitchDirectory => Path.Combine(Root, "Twitch");
    internal string EmoteTiles => Path.Combine(Root, "EmoteTiles-v1");
    internal string ViewerPages => Path.Combine(Root, "ViewerPages");
    internal string FanslyExtension => Path.Combine(Root, "FanslyBrowser");

    // Rooms on the same platform share a WebView2 session. Other platforms stay isolated.
    // Discovery must never reuse the user's signed-in viewer sessions.
    internal string PublicPages(ChatProvider provider) => Path.Combine(Root, "PublicPages", provider.Name);
    internal string ChatPages(ChatProvider provider) => Path.Combine(Root, "ChatPages", provider.Name);
}

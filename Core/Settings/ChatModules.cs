namespace ChatAvi;

// Keep platform selection separate from channel lists. A hidden room still
// belongs to its owner and should survive a settings save or an app restart.
internal sealed class ChatModules
{
    private readonly HashSet<ChatProvider> _enabled = [];

    internal ChatModules(string[]? names = null)
    {
        if (names == null)
        {
            _enabled.Add(ChatProviders.Twitch);
            return;
        }

        foreach (var provider in ChatProviders.All)
            if (names.Contains(provider.Name, StringComparer.OrdinalIgnoreCase))
                _enabled.Add(provider);
    }

    internal bool Twitch => IsEnabled(ChatProviders.Twitch);
    internal bool IsEnabled(ChatProvider provider) => _enabled.Contains(provider);
    internal string[] Names => ChatProviders.All.Where(IsEnabled).Select(p => p.Name).ToArray();

    internal bool SetEnabled(ChatProvider provider, bool enabled) =>
        enabled ? _enabled.Add(provider) : _enabled.Remove(provider);

    internal bool CanConnectTwitch(int channelCount, bool discover) =>
        Twitch && (channelCount > 0 || discover);
}

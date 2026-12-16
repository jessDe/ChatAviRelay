namespace ChatAvi;

// A bare login is the original Twitch bridge format. Never infer a platform
// from a handle or navigate to a URL supplied directly by a profile.
internal static class LobbyChannel
{
    internal static bool IsTwitch(string key) => !key.Contains(':');

    internal static ChatTarget? Viewer(string key)
    {
        if (ChatProviders.Restore(key) is not { } target || target.Key != key) return null;
        if (target.Provider == ChatProviders.Fansly && target.Address.StartsWith("chatroom/")) return null;
        if (target.Provider == ChatProviders.Kick && target.Address is "browse" or "categories" or "dashboard"
            or "settings" or "search" or "login" or "signup" or "following" or "clips" or "videos" or "popout") return null;
        return target;
    }

    internal static ChatProvider? Platform(string? key) => key is not { Length: > 0 and <= 100 } ? null :
        IsTwitch(key) ? TwitchChat.ValidChannel(key) ? ChatProviders.Twitch : null : Viewer(key)?.Provider;

    internal static string Label(string key) => Viewer(key)?.Label ?? "#" + key;

    internal static Uri StreamPage(ChatTarget target)
    {
        if (target.Provider == ChatProviders.Kick) return new Uri("https://kick.com/" + target.Address);
        if (target.Provider == ChatProviders.YouTube && ChatProviders.VideoId(target.Address))
            return new Uri("https://www.youtube.com/watch?v=" + target.Address);
        return target.Page;
    }
}

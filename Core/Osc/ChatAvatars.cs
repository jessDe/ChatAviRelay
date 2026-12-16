namespace ChatAvi;

internal enum AvatarKind { Unknown, Main, Other, Compatible }

internal static class ChatAvatars
{
    // Main, Scuff and Android share the same VRChat blueprint.
    internal const string PublicId = "avtr_c1e4f213-fd13-483a-88e9-3be31807693e";

    internal static AvatarKind Identify(string? id)
    {
        if (id is not { Length: 41 } || !id.StartsWith("avtr_", StringComparison.Ordinal) ||
            !Guid.TryParseExact(id.AsSpan(5), "D", out _)) return AvatarKind.Unknown;
        return string.Equals(id, PublicId, StringComparison.OrdinalIgnoreCase) ? AvatarKind.Main : AvatarKind.Other;
    }

    internal static bool Known(AvatarKind kind) => kind == AvatarKind.Main;
}

internal sealed record AvatarProfile(ChatTheme Theme, Dictionary<SliderSignal, int> Controls);

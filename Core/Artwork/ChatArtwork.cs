using System.Drawing;

namespace ChatAvi;

internal sealed partial class ChatArtwork
{
    public static readonly ChatArtwork Current = FromJson(RelayResources.ReadText("ChatArt.json"));

    // Match the composer's lookup order so every displayed code resolves to its thumbnail.
    public BakedIcon[] PickerEmotes(string room) => nativeNames.Values.Concat(words.Values)
        .Where(icon => icon.Scope == room || icon.Scope == "global")
        .OrderByDescending(icon => icon.Scope == room)
        .ThenByDescending(icon => icon.Provider == "twitch")
        .ThenBy(icon => icon.Name, StringComparer.OrdinalIgnoreCase)
        .DistinctBy(icon => icon.Name, StringComparer.Ordinal)
        .ToArray();

    public RectangleF IconSource(int slot) => new(slot % Columns * 64 + 3, slot / Columns * 64 + 3, 58, 58);
}

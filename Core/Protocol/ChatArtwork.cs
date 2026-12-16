#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace ChatAvi
{
    internal sealed class BakedIcon
    {
        public string Provider { get; set; } = "";
        public string Scope { get; set; } = "";
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public int Slot { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    internal sealed class BakedAnimation
    {
        public int Slot { get; set; }
        public int First { get; set; }
        public int Count { get; set; }
        public int DurationMs { get; set; }
        public int FrameAt(long elapsedMs) => First + (int)(elapsedMs % DurationMs * Count / DurationMs);
    }

    internal sealed partial class ChatArtwork
    {
        public const int FirstBank = FeedLayout.FirstBank, BankCount = FeedLayout.BankCount, Radix = FeedLayout.Radix;
        public const int SymbolBase = FeedLayout.SymbolBase;
        public readonly string[] Channels;
        public readonly int Columns;
        public readonly int ExtraFrameCell;
        private readonly Dictionary<int, BakedIcon> slots = new();
        private readonly Dictionary<int, BakedAnimation> animations;
        private readonly int[] frameTiles;
        private readonly Dictionary<string, BakedIcon> emotes = new();
        private readonly Dictionary<string, BakedIcon> cheermotes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BakedIcon> profiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string, string), BakedIcon> badges = new(), words = new(), nativeNames = new();
        private static readonly Regex Words = new(@"\S+");

        private sealed class Catalog
        {
            public string Channel { get; set; } = "";
            public string[] Channels { get; set; } = Array.Empty<string>();
            public int Columns { get; set; }
            public int ExtraFrameCell { get; set; } = 32;
            public BakedIcon[] Items { get; set; } = Array.Empty<BakedIcon>();
            public BakedAnimation[] Animations { get; set; } = Array.Empty<BakedAnimation>();
            public int[] FrameTiles { get; set; } = Array.Empty<int>();
        }

        public static ChatArtwork FromJson(string json) => new(JsonConvert.DeserializeObject<Catalog>(json)!);
        private ChatArtwork(Catalog catalog)
        {
            Channels = catalog.Channels.Length > 0 ? catalog.Channels : new[] { catalog.Channel };
            Columns = catalog.Columns;
            ExtraFrameCell = catalog.ExtraFrameCell;
            animations = catalog.Animations.ToDictionary(a => a.Slot);
            frameTiles = catalog.FrameTiles;
            foreach (var icon in catalog.Items.OrderBy(i => i.Provider switch { "7tv" => 0, "bttv" => 1, _ => 2 }))
            {
                slots.TryAdd(icon.Slot, icon);
                if (icon.Provider == "channel") profiles[icon.Scope] = icon;
                else if (icon.Provider == "badge") badges[(icon.Scope, icon.Id)] = icon;
                else if (icon.Provider == "cheermote") cheermotes[icon.Id] = icon;
                else if (icon.Provider == "twitch")
                {
                    emotes[icon.Id] = icon;
                    nativeNames.TryAdd((icon.Scope, icon.Name), icon);
                }
                else words.TryAdd((icon.Scope, icon.Name), icon);
            }
        }

        public const int StreamBase = 28 * Radix, StreamPageSize = 4, StreamSlots = 2 * StreamPageSize;
        public static bool IsStream(int slot) => slot >= StreamBase && slot < BankCount * Radix;
        private static readonly BakedIcon streamSize = new BakedIcon { Width = 19, Height = 19 };
        public BakedIcon At(int slot) => IsStream(slot) ? streamSize : slots[slot];
        // Frame addresses at this offset index spare 32px cells in the icon atlas.
        public const int IconAtlasFrameOffset = 1 << 16;
        public const int ExtraAtlasFrameOffset = 2 * IconAtlasFrameOffset;
        public int AnimationTile(int frame) => frameTiles.Length == 0 ? frame : frameTiles[frame];
        public BakedAnimation? AnimationAt(int slot) => animations.TryGetValue(slot, out var animation) ? animation : null;
        public bool HasAnimation(FeedRow row)
        {
            if (row.Background != ChatEffect.None) return true;
            for (int i = 0; i + 1 < row.ContentCells; i++)
            {
                int bank = row.Glyphs[i];
                if (IsBank(bank) && animations.ContainsKey(Decode(bank, row.Glyphs[++i]))) return true;
                if (FeedLayout.IsDrawingBank(bank)) i++;
            }
            return false;
        }
        public static bool IsBank(int value) => value >= FirstBank && value < FirstBank + BankCount;
        public static int Decode(int bank, int low) => (bank - FirstBank) * Radix + low;
        public static string Symbol(BakedIcon icon) => char.ConvertFromUtf32(SymbolBase + icon.Slot);
        public static int? SlotAt(string text, int index)
        {
            if (index < 0 || index + 1 >= text.Length || !char.IsSurrogatePair(text, index)) return null;
            int slot = char.ConvertToUtf32(text, index) - SymbolBase;
            return slot >= 0 && slot < BankCount * Radix ? slot : (int?)null;
        }
        public static string Literal(string value) => FeedLayout.Literal(value);

        public string Emote(string id, string fallback, Func<string,string?>? unknown = null) =>
            emotes.TryGetValue(id, out var icon) ? Symbol(icon) : unknown?.Invoke(id) ?? Literal(fallback);

        public string? ChannelIcon(string login) => profiles.TryGetValue(login, out var icon) ? Symbol(icon) : null;

        public string[] SampleEmoteNames(string room) => nativeNames.Values.Concat(words.Values)
            .Where(icon => icon.Scope == room).OrderByDescending(icon => animations.ContainsKey(icon.Slot))
            .ThenByDescending(icon => icon.Provider == "twitch")
            .ThenBy(icon => icon.Name, StringComparer.Ordinal)
            .Select(icon => icon.Name).Distinct().Take(3).DefaultIfEmpty("Kappa").ToArray();

        public string Badge(string room, string setId, string version)
        {
            var id = setId + "/" + version;
            return badges.TryGetValue((room, id), out var icon) || badges.TryGetValue(("global", id), out icon) ? Symbol(icon) : "";
        }

        public string Cheermote(string prefix, int bits, int tier = 0)
        {
            int minimum = tier > 0 ? tier : bits;
            foreach (int value in CheerTiers)
                if (value <= minimum && cheermotes.TryGetValue(prefix + "/" + value, out var icon))
                    return Symbol(icon);
            return prefix.Equals("cheer", StringComparison.OrdinalIgnoreCase) ? "" : Cheermote("cheer", bits);
        }

        private static readonly int[] CheerTiers = { 100000, 10000, 5000, 1000, 100, 1 };

        // Badge versions are sparse. A channel can have e.g. month 3 and 6
        // but no month 4. Search the originating channel before the globals.
        public string SupportBadge(string room, string set, int version)
        {
            string prefix = set + "/";
            int plan = set == "subscriber" ? version / 1000 * 1000 : 0;
            string Nearest(string scope, int tier, int target)
            {
                int highest = -1;
                BakedIcon? selected = null;
                foreach (var pair in badges)
                {
                    if (pair.Key.Item1 != scope || !pair.Key.Item2.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    if (!int.TryParse(pair.Key.Item2.Substring(prefix.Length), out var id)) continue;
                    if (set == "subscriber" && id / 1000 != tier / 1000) continue;
                    if (id > highest && id <= target) { selected = pair.Value; highest = id; }
                }
                return selected != null ? Symbol(selected) : "";
            }
            string badge = Nearest(room, plan, version);
            if (badge.Length == 0 && plan != 0) badge = Nearest(room, 0, version - plan);
            if (badge.Length != 0 || room == "global") return badge;
            // Global subscriber IDs are not necessarily month counts.
            return set == "subscriber" ? Badge("global", set, "0") : Nearest("global", 0, version);
        }

        // Live messages identify native Twitch emotes by ID. The manual tester also accepts their names.
        public string Text(string room, string value, bool matchNativeNames = false, Func<string,string,string?>? unknown = null) => Words.Replace(Literal(value), word =>
        {
            var local = (room, word.Value);
            var global = ("global", word.Value);
            BakedIcon? icon;
            return (matchNativeNames && nativeNames.TryGetValue(local, out icon)) || words.TryGetValue(local, out icon) ||
                   (matchNativeNames && nativeNames.TryGetValue(global, out icon)) || words.TryGetValue(global, out icon)
                ? Symbol(icon) : unknown?.Invoke(room, word.Value) ?? word.Value;
        });
    }
}

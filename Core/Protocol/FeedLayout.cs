using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ChatAvi
{
    // Saved settings and published avatars use these IDs. Never renumber them to match a picker.
    internal enum ChatTheme
    {
        Classic = 0, Bubbles = 1, LightCards = 2, Pixel = 3, FloatingChat = 4,
        ChannelTabs = 5, Nameplates = 6, IrcLog = 7, MangaBalloons = 8, Newsprint = 9
    }

    // The relay, Unity tester and OSC drag decoder all follow the physical rail's stop order.
    internal static class PublicThemes
    {
        private static readonly (ChatTheme Theme, string Label)[] Stops =
        {
            (ChatTheme.Classic, "Classic"),
            (ChatTheme.Pixel, "Pixel"),
            (ChatTheme.FloatingChat, "Floating chat"),
            (ChatTheme.ChannelTabs, "Channel tabs"),
            (ChatTheme.Nameplates, "Nameplates"),
            (ChatTheme.IrcLog, "IRC log")
        };

        public static readonly string[] Labels = Stops.Select(stop => stop.Label).ToArray();

        // Older profiles may contain a theme that has no public stop. Use Classic.
        public static int IndexOf(ChatTheme theme) => Math.Max(0, Array.FindIndex(Stops, stop => stop.Theme == theme));
        public static ChatTheme At(int index) => index >= 0 && index < Stops.Length ? Stops[index].Theme : ChatTheme.Classic;
    }

    // Compiled into both the Editor tester and the desktop relay.
    internal sealed class FeedRow
    {
        // The low five bits hold the sender length; the other flags travel in the same OSC byte.
        public const int MonospaceFlag = 32, ContinuationFlag = 64, PowerUpFlag = 128;
        // Decorated rows reserve two cells for party artwork and the last cell for the style.
        public const int EffectCells = FeedLayout.Columns - 3;
        public readonly byte[] Glyphs;
        public readonly byte Prefix, Tint;
        public int NameLength => Prefix & 31;
        // Bit 5 selects fixed pitch on continuations. On a first row it distinguishes
        // a sender with no body cells from a room heading (no sender either).
        public bool ChannelLabel => Prefix == MonospaceFlag;
        public bool SenderOnly => !IsContinuation && NameLength > 0 && (Prefix & MonospaceFlag) != 0;
        public bool Monospace => IsContinuation && (Prefix & MonospaceFlag) != 0;
        public bool IsContinuation => (Prefix & ContinuationFlag) != 0;
        public int ContentCells => (Prefix & PowerUpFlag) != 0 ? EffectCells : FeedLayout.Columns;
        private int EffectCode => (Prefix & PowerUpFlag) != 0 ? Glyphs[FeedLayout.Columns-1] : 0;
        public ChatEffect Background => EffectCode > 0 && EffectCode < (int)ChatEffect.Gigantify ? (ChatEffect)EffectCode : ChatEffect.None;
        public int GiantSlice => EffectCode >= (int)ChatEffect.Gigantify ? EffectCode - (int)ChatEffect.Gigantify : -1;
        public static readonly FeedRow Blank = new FeedRow(new byte[FeedLayout.Columns], 0, 0);

        public FeedRow(byte[] glyphs, byte prefix, byte tint)
        {
            Glyphs = glyphs;
            Prefix = prefix;
            Tint = tint;
        }
    }

    internal static partial class FeedLayout
    {
        public const int Columns = 27, Rows = 20, Width = 250, Height = 456;
        // Layout uses 0..19 for rows, 20 for slider, 21 for projection, 22 for radius and 28 for theme.
        // Cell 28 otherwise holds a tint, percentage or tile selector (at most 240).
        // Keep 251..254 compatible with the original four presets.
        public static int ThemeCode(ChatTheme theme) => (int)theme < 4 ? 251 + (int)theme : 241 + (int)theme;
        public const int IrcWidth = 9;
        public static bool NeedsRewrap(ChatTheme before, ChatTheme after) => before != after &&
            (before == ChatTheme.ChannelTabs || after == ChatTheme.ChannelTabs ||
             before == ChatTheme.IrcLog || after == ChatTheme.IrcLog);
        public const int Margin = 10, ContinuationIndent = 10;
        public const int FirstBank = 95, BankCount = 32, Radix = 255, SymbolBase = 0xF0000;
        public const int DrawingBank = 127, DrawingWidth = 10;
        private const int DrawingBase = 0x10000, Newline = -1, NonBreakingSpace = -2;
        private const string Extras = "…‘’“”–—€ŒœŠšŽžŸ•™←→♥★✓ĄąĆćĘęŁł";
        private static readonly int[] Palette = { 0xD57AFF, 0x55C5FF, 0xFF668F, 0x4AE0A0, 0xFFAC66, 0xA295FF, 0xFFD66C, 0x44D9DA };

        public static bool IsDrawingBank(int value) => value == DrawingBank || value == DrawingBank + 1;

        // Literal input must never select an internal emote by its private-use code point.
        public static string Literal(string value)
        {
            var clean = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (!char.IsSurrogate(c)) { clean.Append(c); continue; }
                if (!char.IsSurrogatePair(value, i)) { clean.Append('?'); continue; }
                int scalar = char.ConvertToUtf32(value, i);
                if (scalar >= SymbolBase && scalar < SymbolBase + BankCount * Radix) clean.Append('?');
                else clean.Append(value, i, 2);
                i++;
            }
            return clean.ToString();
        }

        internal static int Glyph(string element)
        {
            int scalar = char.IsSurrogatePair(element, 0) ? char.ConvertToUtf32(element, 0) : element[0];
            if (scalar >= SymbolBase && scalar < SymbolBase + BankCount * Radix) return scalar;
            if (scalar >= 0x2500 && scalar <= 0x259F) return DrawingBase + scalar - 0x2500;
            if (scalar >= 0x2800 && scalar <= 0x28FF) return DrawingBase + 160 + scalar - 0x2800;
            if (element.Length > 1 && scalar <= 0xFF && char.IsLetter((char)scalar))
            {
                string composed = element.Normalize();
                if (composed.Length == 1) scalar = composed[0];
            }
            if (scalar >= ' ' && scalar <= '~' || scalar >= 0xA1 && scalar <= 0xFF) return scalar - ' ';
            int extra = scalar <= char.MaxValue ? Extras.IndexOf((char)scalar) : -1;
            return extra < 0 ? '?' - ' ' : 224 + extra;
        }

        private static byte ColorCode(string hex, string name)
        {
            int rgb;
            if (hex.Length != 7 || hex[0] != '#' || !int.TryParse(hex.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
            {
                uint hash = 2166136261;
                foreach (char c in name) hash = unchecked((hash ^ c) * 16777619);
                rgb = Palette[hash % Palette.Length];
            }
            int r = rgb >> 16, g = (rgb >> 8) & 255, b = rgb & 255;
            if (Math.Max(r, Math.Max(g, b)) < 128) { r = (r + 168) / 2; g = (g + 168) / 2; b = (b + 168) / 2; }
            return (byte)(((r + 25) / 51) * 36 + ((g + 25) / 51) * 6 + (b + 25) / 51);
        }

        public static IEnumerable<FeedRow> WrapPost(ChatMessage post, ChatTheme theme, string previousOrigin,
            Func<byte, bool, float> advance, Func<int, int> iconWidth)
        {
            bool tabs = theme == ChatTheme.ChannelTabs && post.Origin.Length > 0;
            if (tabs && previousOrigin != post.Origin)
            {
                var heading = new byte[Columns];
                int index = 0;
                if (ChatArtwork.SlotAt(post.OriginIcon,0) is int slot)
                {
                    PutIcon(heading,0,slot);
                    index = 2;
                }
                foreach (char c in post.Origin)
                {
                    if (index >= Columns) break;
                    heading[index++] = (byte)Glyph(c.ToString());
                }
                yield return new FeedRow(heading,FeedRow.MonospaceFlag,ColorCode("",post.Origin));
            }
            string badges = tabs ? post.PlatformPrefix + post.Badges : post.SenderPrefix;
            bool irc = theme == ChatTheme.IrcLog;
            if (irc) badges = post.DisplayTime.ToLocalTime().ToString("HH:mm ",CultureInfo.InvariantCulture) + badges + "<";
            foreach (var row in Wrap(post.Name,TwitchSupport.LayoutBody(post),post.Color,badges,advance,iconWidth,post.Effect,post.EffectSlot,irc))
                yield return row;
        }

        public static IEnumerable<FeedRow> Wrap(string name, string body, string color, string badges,
            Func<byte, bool, float> advance, Func<int, int> iconWidth, ChatEffect effect = ChatEffect.None, int effectSlot = -1,
            bool irc = false)
        {
            var glyphs = new List<int>();
            body = body.Replace("\r\n", "\n").Replace('\r', '\n');
            bool multiline = body.IndexOf('\n') >= 0;
            void Append(string text)
            {
                var it = StringInfo.GetTextElementEnumerator(text);
                int column = 0;
                while (it.MoveNext())
                {
                    string element = it.GetTextElement();
                    char c = element[0];
                    if (c == '\n') { glyphs.Add(Newline); column = 0; continue; }
                    if (c == '\t')
                    {
                        int count = 4 - column % 4;
                        for (int j = 0; j < count; j++) glyphs.Add(0);
                        column += count;
                        continue;
                    }
                    if (char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(element, 0) == UnicodeCategory.Format) continue;
                    glyphs.Add(c == '\u00a0' ? NonBreakingSpace : char.IsWhiteSpace(c) ? 0 : Glyph(element));
                    column++;
                }
            }
            Append(badges + name + (irc ? ">" : ":"));
            int nameEnd = glyphs.Count;
            if (multiline && !body.StartsWith("\n", StringComparison.Ordinal)) glyphs.Add(Newline);
            else if (!multiline && body.Length > 0) glyphs.Add(0);
            Append(body);
            byte tint = ColorCode(color, name);
            bool background = effect != ChatEffect.None && effect != ChatEffect.Gigantify;
            int capacity = background ? FeedRow.EffectCells : Columns;

            // Wrap each explicit line separately, including empty and indented lines.
            int start = 0;
            while (start <= glyphs.Count)
            {
                int limit = glyphs.IndexOf(Newline, start);
                if (limit < 0) limit = glyphs.Count;
                bool fixedPitch = multiline && start >= nameEnd;
                do
                {
                    bool continuation = start > 0;
                    int availableWidth = Width - 2 * Margin - (continuation ? ContinuationIndent : 0);
                    int end = start, slots = 0, separator = -1;
                    float width = 0;
                    while (end < limit)
                    {
                        // Nonbreaking spaces have the same advance and wire value
                        // as regular spaces, but cannot be a soft-wrap boundary.
                        int glyph = glyphs[end] == NonBreakingSpace ? 0 : glyphs[end];
                        int cost = glyph >= DrawingBase ? 2 : 1;
                        float pixels = glyph >= SymbolBase ? iconWidth(glyph - SymbolBase) + 2 :
                            glyph >= DrawingBase || fixedPitch ? DrawingWidth : irc ? IrcWidth : advance((byte)glyph, end < nameEnd);
                        if (slots + cost > capacity || (width + pixels > availableWidth && end > start)) break;
                        // Only a single inter-word space can be consumed by a soft line break.
                        if (!fixedPitch && !(irc && end == 5) && glyphs[end] == 0 && end > start && glyphs[end - 1] != 0 &&
                            end + 1 < limit && glyphs[end + 1] != 0) separator = end;
                        slots += cost;
                        width += pixels;
                        end++;
                    }
                    int next = end;
                    if (!fixedPitch && end < limit)
                    {
                        if (glyphs[end] == 0 && glyphs[end - 1] != 0 && end + 1 < limit && glyphs[end + 1] != 0) next++;
                        else if (glyphs[end] != 0 && separator > start) { end = separator; next = separator + 1; }
                    }
                    var cells = new byte[Columns];
                    int cursor = 0, prefix = 0;
                    bool hasBody = false;
                    for (int i = start; i < end; i++)
                    {
                        int glyph = glyphs[i] == NonBreakingSpace ? 0 : glyphs[i];
                        if (glyph >= DrawingBase)
                        {
                            bool art = glyph >= SymbolBase;
                            int index = glyph - (art ? SymbolBase : DrawingBase);
                            cells[cursor++] = (byte)((art ? FirstBank : DrawingBank) + index / Radix);
                            cells[cursor++] = (byte)(index % Radix);
                        }
                        else cells[cursor++] = (byte)glyph;
                        if (i < nameEnd) prefix = cursor;
                        else if (glyph != 0) hasBody = true;
                    }
                    // Stacked themes must not reserve a second line here when the first
                    // word, ASCII drawing or giant emote starts on the following row.
                    bool senderOnly = !continuation && !hasBody && (next < glyphs.Count ||
                        (effect == ChatEffect.Gigantify && effectSlot >= 0));
                    int style = prefix | (fixedPitch || senderOnly ? FeedRow.MonospaceFlag : 0) | (continuation ? FeedRow.ContinuationFlag : 0);
                    if (background)
                    {
                        style |= FeedRow.PowerUpFlag;
                        cells[Columns-1] = (byte)effect;
                        if (effect == ChatEffect.EmoteParty && effectSlot >= 0)
                            PutIcon(cells, FeedRow.EffectCells, effectSlot);
                    }
                    yield return new FeedRow(cells, (byte)style, tint);
                    start = next;
                } while (start < limit);
                start = limit + 1;
            }
            if (effect == ChatEffect.Gigantify && effectSlot >= 0)
                for (int slice = 0; slice < 3; slice++)
                {
                    var cells = new byte[Columns];
                    PutIcon(cells, 0, effectSlot);
                    cells[Columns-1] = (byte)((int)ChatEffect.Gigantify + slice);
                    yield return new FeedRow(cells, FeedRow.PowerUpFlag | FeedRow.ContinuationFlag, tint);
                }
        }

        private static void PutIcon(byte[] cells, int index, int slot)
        {
            cells[index] = (byte)(FirstBank + slot / Radix);
            cells[index+1] = (byte)(slot % Radix);
        }
    }

#nullable enable
    internal sealed class FeedHistory
    {
        public FeedRow[] Lines { get; } = new FeedRow[FeedLayout.Rows];
        private readonly ChatMessage?[] owners = new ChatMessage?[FeedLayout.Rows];
        // Maps ring positions to stable avatar renderers. Moderation can move a surviving line
        // on screen without resending its glyphs or temporarily showing it in two places.
        private readonly int[] slots = new int[FeedLayout.Rows];
        public int Top { get; private set; }
        private readonly FeedRow initialLine;
        public FeedHistory() : this(FeedRow.Blank) { }
        public FeedHistory(FeedRow initialLine)
        {
            this.initialLine = initialLine;
            Reset();
        }
        public void Reset()
        {
            Clear();
            Lines[Lines.Length - 1] = initialLine;
        }
        public void Clear()
        {
            for (int i = 0; i < Lines.Length; i++)
            {
                Lines[i] = FeedRow.Blank;
                owners[i] = null;
                slots[i] = i;
            }
            Top = 0;
        }
        public int SlotAt(int screenRow) => slots[(Top + screenRow) % slots.Length];
        public int Offset(int slot) => (Array.IndexOf(slots, slot) - slot + slots.Length) % slots.Length;
        public int LayoutCode(int slot) => Offset(slot) + (Lines[slot] == FeedRow.Blank ? 32 : 0);
        public ChatMessage? OwnerAt(int screenRow) => owners[SlotAt(screenRow)];
        public ChatMessage? Latest => OwnerAt(FeedLayout.Rows - 1);

        public bool RefreshArtwork(Func<ChatMessage,bool> refresh, Func<ChatMessage,string,IEnumerable<FeedRow>> wrap)
        {
            var updated = new List<(FeedRow row, ChatMessage? owner)>();
            bool changed = false;
            string previousOrigin = "";
            for (int i = 0; i < slots.Length;)
            {
                int first = i, slot = SlotAt(i++);
                var owner = owners[slot];
                if (owner == null)
                {
                    if (Lines[slot] != FeedRow.Blank) updated.Add((Lines[slot], null));
                    continue;
                }
                while (i < slots.Length && owners[SlotAt(i)] == owner) i++;
                if (refresh(owner))
                {
                    var rows = wrap(owner,previousOrigin).ToList();
                    // A long message may already have scrolled partly out of history.
                    int skip = Lines[slot].IsContinuation ? Math.Max(0, rows.Count - (i-first)) : 0;
                    foreach (var row in rows.Skip(skip)) updated.Add((row,owner));
                    changed = true;
                }
                else for (int n=first; n<i; n++) updated.Add((Lines[SlotAt(n)],owner));
                previousOrigin = owner.Origin;
            }
            if (!changed) return false;
            Clear();
            foreach (var item in updated.Skip(Math.Max(0,updated.Count-slots.Length))) Append(item.row,item.owner);
            return true;
        }

        public bool Remove(ChatRemoval removal)
        {
            bool changed = false;
            for (int i = 0; i < Lines.Length; i++)
            {
                var owner = owners[i];
                if (owner == null || !removal.Matches(owner)) continue;
                Lines[i] = FeedRow.Blank;
                owners[i] = null;
                changed = true;
            }
            if (!changed) return false;
            var ordered = new int[slots.Length];
            int blank = 0, kept = 0;
            foreach (var row in Lines) if (row == FeedRow.Blank) kept++;
            for (int r = 0; r < slots.Length; r++)
            {
                int slot = SlotAt(r);
                if (Lines[slot] == FeedRow.Blank) ordered[blank++] = slot;
                else ordered[kept++] = slot;
            }
            for (int r = 0; r < slots.Length; r++) slots[(Top + r) % slots.Length] = ordered[r];
            return true;
        }

        public int Append(FeedRow row, ChatMessage? owner = null)
        {
            int slot = slots[Top];
            Lines[slot] = row;
            owners[slot] = owner;
            Top = (Top + 1) % Lines.Length;
            return slot;
        }
    }
}

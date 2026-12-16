namespace ChatAvi;

internal sealed partial class StreamedEmotes
{
    internal string? FanslyVerified() => Find(new("verified", "fansly-check", "verified:fansly"));

    // Keep the first frame in history. Additional samples use spare
    // banks and can be reclaimed by chat artwork at any time.
    internal string? FanslyArt(EmoteSource[] frames)
    {
        string? symbol = Find(frames[0]);
        if (symbol == null || frames.Length == 1) return symbol;
        var owner = entries.First(e => e?.Source.Url == frames[0].Url && e.Parent == null)!;
        for (int i = 1; i < frames.Length; i++) Find(frames[i], owner);
        return symbol;
    }

    private bool IsVisible(Entry entry)
    {
        var root = entry.Parent ?? entry;
        return pinned(Slot(root.Bank, root.Generation));
    }

    internal bool HasMotion => entries.Any(e => e is { Parent: not null, Ready: true } && IsVisible(e));

    internal int FrameSlot(int slot, int phase, out bool animated)
    {
        animated = false;
        if (!ChatArtwork.IsStream(slot)) return slot;
        Span<int> slots = stackalloc int[ChatArtwork.StreamSlots];
        int count = 1;
        slots[0] = slot;
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            if (e?.Parent is not { } root || e.Bank != i || !e.Ready || Slot(root.Bank, root.Generation) != slot) continue;
            slots[count++] = Slot(i, e.Generation);
        }
        animated = count > 1;
        return slots[phase % count];
    }

    // Substituting two glyph bytes keeps every line, wrap and offset intact.
    // The same avatar protocol works for both static and animated stickers.
    internal byte[] FrameGlyphs(FeedRow row, int phase, out bool animated)
    {
        animated = false;
        var cells = row.Glyphs;
        for (int i = 0; i+1 < row.ContentCells; i++)
        {
            byte bank = cells[i];
            if (FeedLayout.IsDrawingBank(bank)) { i++; continue; }
            if (!ChatArtwork.IsBank(bank)) continue;
            int slot = ChatArtwork.Decode(bank, cells[++i]);
            int frame = FrameSlot(slot, phase, out bool moving);
            animated |= moving;
            if (frame == slot) continue;
            if (cells == row.Glyphs) cells = (byte[])cells.Clone();
            cells[i-1] = (byte)(ChatArtwork.FirstBank + frame / ChatArtwork.Radix);
            cells[i] = (byte)(frame % ChatArtwork.Radix);
        }
        return cells;
    }
}

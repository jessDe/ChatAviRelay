namespace ChatAvi;

internal sealed class TrainPassengers
{
    internal readonly int[] Seats = new int[6];
    private string? room;
    private int[] fallback = [];

    internal bool Update(string channel, FeedHistory history)
    {
        if (room != channel)
        {
            room = channel;
            fallback = ChatArtwork.Current.PickerEmotes(channel)
                .OrderByDescending(icon => icon.Scope == channel)
                .ThenByDescending(icon => ChatArtwork.Current.AnimationAt(icon.Slot) != null)
                .Select(icon => icon.Slot).Distinct().Take(Seats.Length).ToArray();
        }
        Span<int> next = stackalloc int[6];
        int count = 0;
        for (int r = FeedLayout.Rows - 1; r >= 0 && count < next.Length; r--)
        {
            var line = history.Lines[history.SlotAt(r)];
            if (line.ChannelLabel) continue;
            for (int i = line.NameLength; i + 1 < line.ContentCells && count < next.Length; i++)
            {
                byte bank = line.Glyphs[i];
                if (FeedLayout.IsDrawingBank(bank)) { i++; continue; }
                if (!ChatArtwork.IsBank(bank)) continue;
                int slot = ChatArtwork.Decode(bank,line.Glyphs[++i]);
                if (!next[..count].Contains(slot)) next[count++] = slot;
            }
        }
        foreach (int slot in fallback)
            if (count < next.Length && !next[..count].Contains(slot)) next[count++] = slot;
        next[count..].Fill(-1);
        if (next.SequenceEqual(Seats)) return false;
        next.CopyTo(Seats);
        return true;
    }
}

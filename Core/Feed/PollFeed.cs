using System.Globalization;

namespace ChatAvi;

// Pin poll rows to fixed wire slots. Ordinary messages retain their local history slots.
internal sealed class PollFeed
{
    internal const int Header = 16, Question = 17, Choice = 18, LabelCells = 25;
    internal FeedRow[] Rows { get; private set; } = [];
    private readonly int[] source = Enumerable.Range(0, FeedLayout.Rows).ToArray();
    private readonly Queue<int> labels = new(), chat = new();
    internal bool Pending => labels.Count + chat.Count > 0;
    internal int Next() => labels.Count > 0 ? labels.Dequeue() : chat.Dequeue();

    internal void Update(FeedHistory history, TwitchPoll? poll)
    {
        var old = Rows;
        Rows = poll == null ? [] : Build(poll);
        if (Rows.Length != old.Length)
        {
            var before = (int[])source.Clone();
            RefreshMapping(history);
            // Carry unsent writes through a resize, including a poll closed during its first transmission.
            var unsent = labels.Concat(chat).ToHashSet();
            labels.Clear();
            chat.Clear();
            for (int w = 0; w < source.Length; w++)
                if (w < Math.Max(Rows.Length,old.Length) || source[w] != before[w] || unsent.Contains(w)) Mark(w);
            return;
        }
        for (int i = 0; i < Rows.Length; i++)
            if (old[i].Tint != Rows[i].Tint || !old[i].Glyphs.AsSpan().SequenceEqual(Rows[i].Glyphs))
                Mark(i);
    }

    internal void RepaintAll()
    {
        labels.Clear();
        chat.Clear();
        for (int i = 0; i < FeedLayout.Rows; i++) Mark(i);
    }

    internal void RepaintChat(FeedHistory history)
    {
        // The layout command already hides blank slots. Start with the newest
        // message and leave pending poll updates at the front of the queue.
        chat.Clear();
        for (int r = FeedLayout.Rows - 1; r >= Rows.Length; r--)
            if (history.Lines[history.SlotAt(r)] != FeedRow.Blank) Mark(WireAt(history,r));
    }
    private void Mark(int slot)
    {
        var queue = slot < Rows.Length ? labels : chat;
        if (!queue.Contains(slot)) queue.Enqueue(slot);
    }

    internal void RefreshMapping(FeedHistory history, bool repaintChanges = false)
    {
        if (Rows.Length == 0) { for (int i = 0; i < source.Length; i++) source[i] = i; return; }
        Span<bool> visible = stackalloc bool[FeedLayout.Rows];
        visible.Clear();
        for (int r = Rows.Length; r < source.Length; r++) visible[history.SlotAt(r)] = true;
        for (int w = 0; w < source.Length; w++)
        {
            int s = source[w];
            if (w >= Rows.Length && s >= 0 && visible[s]) visible[s] = false;
            else source[w] = -1;
        }
        for (int s = 0; s < source.Length; s++)
        {
            if (!visible[s]) continue;
            int w = s >= Rows.Length && source[s] < 0 ? s : Array.IndexOf(source, -1, Rows.Length);
            source[w] = s;
            if (repaintChanges) Mark(w);
        }
    }

    internal int WireAt(FeedHistory history, int screenRow) => screenRow < Rows.Length ? screenRow :
        Rows.Length == 0 ? history.SlotAt(screenRow) : Array.IndexOf(source,history.SlotAt(screenRow),Rows.Length);

    internal (FeedRow row,int offset) Read(FeedHistory history, int wire)
    {
        if (wire < Rows.Length) return (Rows[wire],0);
        int s = source[wire];
        return (history.Lines[s], (history.Offset(s)+s-wire+FeedLayout.Rows) % FeedLayout.Rows);
    }

    private static FeedRow[] Build(TwitchPoll poll)
    {
        var rows = new List<FeedRow>();
        static byte[] Encode(string value)
        {
            var chars = new List<byte>();
            var it = StringInfo.GetTextElementEnumerator(value);
            while (it.MoveNext())
            {
                string text = it.GetTextElement();
                int glyph = char.IsWhiteSpace(text[0]) ? 0 : FeedLayout.Glyph(text);
                chars.Add((byte)(glyph is >= 0 and <= 254 ? glyph : '?' - ' '));
            }
            return chars.ToArray();
        }
        void Add(ReadOnlySpan<byte> label, int kind, int percent = 0)
        {
            var cells = new byte[FeedLayout.Columns];
            label[..Math.Min(label.Length,LabelCells)].CopyTo(cells);
            bool bold = kind != Choice;
            float width = cells.Take(Math.Min(label.Length,LabelCells)).Sum(g => FeedLayout.Advance(g,bold));
            float scale = Math.Min(.82f, (kind == Choice ? 192 : 230) / Math.Max(1,width));
            cells[25] = (byte)Math.Round(scale * 254);
            cells[26] = (byte)kind;
            rows.Add(new FeedRow(cells,FeedRow.PowerUpFlag,(byte)percent));
        }
        Add(Encode(poll.Final ? "Poll results" : "Live poll"),Header);
        var title = Encode(poll.Title).Take(60).ToArray();
        int pos = 0;
        while (pos < title.Length)
        {
            int n = Math.Min(LabelCells,title.Length-pos);
            if (pos+n < title.Length)
            {
                int space = Array.LastIndexOf(title,(byte)0,pos+n,n);
                if (space > pos && title.Length-space-1 <= (3-rows.Count)*LabelCells) n = space-pos;
            }
            Add(title.AsSpan(pos,n),Question);
            pos += n;
            while (pos < title.Length && title[pos] == 0) pos++;
        }
        for (int i = 0; i < poll.Choices.Length; i++) Add(Encode(poll.Choices[i]),Choice,poll.Percent(i));
        rows[0].Glyphs[25] = (byte)rows.Count;
        return rows.ToArray();
    }
}

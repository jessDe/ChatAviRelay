namespace ChatAvi;

// A row echo proves only that the local OSC path is working. There is no
// acknowledgement from other players. Never wait for one to drain the queue.
internal sealed class RowFeedback
{
    private readonly Dictionary<int, long> sent = new();
    private readonly HashSet<int> repairs = new();
    private int received, missed, delay;
    private long lastEcho;

    internal bool Recent(long now) => lastEcho != 0 && now - lastEcho < 6_000;
    internal int ExtraDelay(long now) => Recent(now) ? delay : 0;

    internal void Sent(int row, long now)
    {
        if (row is < 0 or >= FeedLayout.Rows) return;
        Expire(now);
        sent[row] = now;
        repairs.Remove(row);
    }

    internal void Echo(int row, long now)
    {
        if (!sent.Remove(row)) return;
        lastEcho = now;
        received++;
        repairs.Remove(row);
    }

    private void Expire(long now)
    {
        // A disabled or filtered return port must not throttle a healthy feed.
        if (!Recent(now)) { received = missed = delay = 0; repairs.Clear(); }
        foreach (var (row, time) in sent)
        {
            if (now - time < 800) continue;
            sent.Remove(row);
            if (!Recent(now)) continue;
            repairs.Add(row);
            missed++;
        }
        if (received + missed < 12) return;
        if (received >= 3 && missed >= 3) delay = Math.Min(50, delay + 10);
        else if (missed <= 1) delay = Math.Max(0, delay - 5);
        received = missed = 0;
    }

    internal int? TakeRepair(int lastSlot)
    {
        foreach (int row in repairs)
            if (row != lastSlot) { repairs.Remove(row); return row; }
        return null;
    }
}

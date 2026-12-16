namespace ChatAvi;

internal sealed class PollSchedule
{
    private const int FirstRepairMs = 2_500;
    private const int RepairIntervalMs = 3_100;

    private bool yieldToChat;
    private long repairAt;
    private int nextRow;

    public long HoldUntil { get; private set; }

    public void Started(long now)
    {
        nextRow = 0;
        repairAt = now + FirstRepairMs;
    }

    public void Closed() => HoldUntil = 0;

    public bool TakeUpdateTurn(bool pending, bool chatWaiting)
    {
        // A poll repaint can span several packets. Busy chat gets every other
        // turn, while idle periods can drain the entire repaint consecutively.
        bool send = pending && (!chatWaiting || !yieldToChat);
        yieldToChat = send;
        return send;
    }

    public int? TakeRepairRow(long now, int rowCount)
    {
        if (rowCount == 0 || now < repairAt) return null;
        // A viewer arriving mid-poll needs all rows, even those with no votes.
        int row = nextRow++ % rowCount;
        HoldUntil = now + OscTiming.RemoteSampleMs;
        repairAt = now + RepairIntervalMs;
        return row;
    }
}

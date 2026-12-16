namespace ChatAvi;

// All deadlines are monotonic milliseconds. The caller supplies the clock so
// timing can be tested without delays or a running WinUI dispatcher.
internal sealed class TrainSchedule
{
    private const int ProgressIntervalMs = 1_500;
    private const int PassengerIntervalMs = 1_000;
    private const int ActiveRefreshMs = 4_500;
    private const int FullSyncIntervalMs = 10_000;
    private const int StopRepeatMs = 750;
    private const int StopRefreshMs = 20_000;
    private const int StopAttempts = 3;

    private long lastSentAt;
    private long nextFullSync;
    private int stopsRemaining;
    private bool visibilityChanged;

    public HypeTrainStatus? Current { get; private set; }
    public long DueAt { get; private set; } = long.MaxValue;
    public long HoldUntil { get; private set; }
    public bool NeedsStop => Current != null || stopsRemaining > 0;

    public bool Update(HypeTrainStatus? status, long now)
    {
        if (Current == null && status == null) return false;

        bool continuing = Current != null && status != null;
        Current = status;
        stopsRemaining = status == null ? StopAttempts : 0;
        if (continuing)
        {
            RequestUpdate(now, ProgressIntervalMs);
        }
        else
        {
            visibilityChanged = true;
            DueAt = now;
        }
        return true;
    }

    public void PassengersChanged(long now)
    {
        if (Current != null) RequestUpdate(now, PassengerIntervalMs);
    }

    private void RequestUpdate(long now, int interval)
    {
        // Coalesce bursts without postponing a packet already scheduled sooner.
        long earliest = Math.Max(now, lastSentAt + interval);
        DueAt = Math.Min(DueAt, earliest);
    }

    public void PortChanged(long now)
    {
        if (Current != null) DueAt = now;
    }

    public void FeedCleared(long now)
    {
        // Clear a stale train on a newly loaded avatar, but leave an active
        // train and any outstanding stop sequence alone.
        if (NeedsStop) return;
        stopsRemaining = 1;
        DueAt = now + StopRepeatMs;
    }

    public void Sent(long now, bool chatActive)
    {
        lastSentAt = now;
        if (visibilityChanged || (Current != null && now >= nextFullSync))
        {
            visibilityChanged = false;
            HoldUntil = now + OscTiming.RemoteSampleMs;
            nextFullSync = now + FullSyncIntervalMs;
        }

        if (Current != null)
        {
            DueAt = now + ActiveRefreshMs;
            return;
        }

        if (stopsRemaining > 0) stopsRemaining--;
        DueAt = stopsRemaining > 0 ? now + StopRepeatMs
            : chatActive ? now + StopRefreshMs : long.MaxValue;
    }
}

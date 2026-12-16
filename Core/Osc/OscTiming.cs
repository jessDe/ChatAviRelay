namespace ChatAvi;

internal static class OscTiming
{
    // Commands share the row parameters. Leave them in place long enough
    // for other clients to observe changes before switching back to chat.
    internal const int RemoteSampleMs = 1_000;
    internal const int CommandRepeatMs = 250;

    internal static int RowIntervalMs(int rowsPerSecond, bool hasWork, bool lastWasCommand)
    {
        if (!hasWork || lastWasCommand) return RemoteSampleMs;
        return (int)Math.Ceiling(1000d / rowsPerSecond);
    }

    internal static long NextDeadline(long lastSentAt, long feedDueAt, long trainDueAt, long holdUntil)
    {
        long due = feedDueAt;
        if (trainDueAt != long.MaxValue && trainDueAt <= due)
            due = Math.Max(trainDueAt, lastSentAt + CommandRepeatMs);
        return Math.Max(due, holdUntil);
    }
}

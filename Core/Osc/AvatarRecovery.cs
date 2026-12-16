namespace ChatAvi;

internal enum RecoveryStep { None, Replay, Controls }

// One destination, one session. Only restore deliberate changes. The initial
// values of the relay controls may differ from the wearer's saved settings.
internal sealed class AvatarRecovery
{
    private readonly Dictionary<SliderSignal, int> settings = new();
    private int? avatar;
    private long loadingUntil, protectUntil, retryAt, refreshAt, replayAt, retryUntil, nextCorrection;
    private bool pending;
    private long confirmLiteAt;
    private long waitForFeedback;

    internal IReadOnlyDictionary<SliderSignal, int> Settings => settings;
    internal bool IsLoading => loadingUntil != 0;
    internal bool WaitingForReplay => pending;

    internal void Feedback(long now)
    {
        if (waitForFeedback == 0 || pending || IsLoading) return;
        // A slow avatar may have missed both initial sends. Replay immediately
        // on its first late response rather than waiting for another timeout.
        if (now - waitForFeedback >= 4_000) Entered(now);
        waitForFeedback = 0;
        replayAt = 0;
    }

    internal void Edited(SliderSignal signal, int value, long now)
    {
        Remember(signal, value);
        if (!pending && !IsLoading) retryAt = now + 1_500;
    }

    internal void Load(AvatarProfile profile)
    {
        settings.Clear();
        if (profile.Controls == null) return;
        foreach (var (signal, value) in profile.Controls)
        {
            bool valid = signal switch
            {
                SliderSignal.Mount => value is >= 0 and <= 3,
                SliderSignal.Size => value is >= 1 and <= 8,
                SliderSignal.Radius => value is >= 1 and <= ThemeSlider.MaxRadius,
                SliderSignal.Accurate or SliderSignal.Project or SliderSignal.Visible or SliderSignal.HideLocal => value is 0 or 1,
                _ => false
            };
            if (valid) Remember(signal, value);
        }
    }

    internal void Remember(SliderSignal signal, int value)
    {
        if (signal is SliderSignal.Drag or SliderSignal.AvatarChanged or SliderSignal.ReceiverReset or SliderSignal.Row)
            throw new ArgumentOutOfRangeException(nameof(signal));
        if (signal == SliderSignal.Accurate) confirmLiteAt = 0;
        settings[signal] = value;
    }

    internal bool AcceptInput(SliderSignal signal, int value, long now)
    {
        // A newly loaded avatar can echo its defaults both before and after
        // /avatar/change. Keep the last selections through the startup burst.
        bool restoring = now < loadingUntil || now < protectUntil;
        if (signal == SliderSignal.Drag) return now >= loadingUntil && !pending;
        if (settings.TryGetValue(signal, out int wanted) && value != wanted)
        {
            if (restoring || signal != SliderSignal.Accurate)
            {
                // Correct a conflicting return value without starting a feedback
                // loop or replaying all of chat on every delayed packet.
                if (!pending && retryAt == 0 && now >= nextCorrection && now >= loadingUntil)
                {
                    retryAt = now + 500;
                    nextCorrection = now + 5_000;
                }
                return false;
            }
        }

        // Expressions can switch modes. Show Lite immediately, but wait briefly
        // before replacing a remembered Accurate if this was a reset echo.
        if (!restoring && signal == SliderSignal.Accurate)
        {
            if (value == 1) Remember(signal, value);
            else if (settings.GetValueOrDefault(signal) == 1) confirmLiteAt = now + 2_000;
        }
        return true;
    }

    internal void Loading(long now)
    {
        confirmLiteAt = 0;
        loadingUntil = now + 90_000;
        waitForFeedback = 0;
        replayAt = 0;
        retryAt = 0;
        pending = false;
    }

    internal bool AvatarChanged(int id, long now)
    {
        bool different = avatar.HasValue && avatar != id;
        avatar = id;
        if (different || id == (int)AvatarKind.Other) settings.Clear();
        Entered(now);
        return different;
    }

    internal void Entered(long now)
    {
        confirmLiteAt = 0;
        loadingUntil = 0;
        protectUntil = now + 4_000;
        waitForFeedback = now;
        retryUntil = now + 45_000;
        if (pending) return;
        pending = true;
        retryAt = now + 500;
    }

    internal RecoveryStep TakeStep(long now, bool sendOnly, bool hasFeedback = true)
    {
        if (confirmLiteAt != 0 && now >= confirmLiteAt) Remember(SliderSignal.Accurate, 0);
        if (now < loadingUntil) return RecoveryStep.None;
        if (loadingUntil != 0) Entered(now);
        if (hasFeedback && !pending) replayAt = 0;
        if (retryAt != 0 && now < retryAt) return RecoveryStep.None;
        if (pending || (!hasFeedback && replayAt != 0 && now >= replayAt && now < retryUntil))
        {
            pending = false;
            retryAt = now + 2_000;
            replayAt = now + 10_000;
            return RecoveryStep.Replay;
        }
        // A remote send-only device cannot announce world changes. Refresh
        // its selected controls periodically without interrupting chat rows.
        if (retryAt == 0 && (!sendOnly || now < refreshAt)) return RecoveryStep.None;
        retryAt = 0;
        refreshAt = now + 15_000;
        return settings.Count == 0 ? RecoveryStep.None : RecoveryStep.Controls;
    }
}

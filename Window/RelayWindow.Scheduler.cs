using Microsoft.UI.Dispatching;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private const int LayoutRepairMs = 20_000;
    private const int RowsPerLogoPacket = 4;
    private readonly DispatcherQueueTimer _clock;
    private long _lastSentAt = -OscTiming.RemoteSampleMs, _timerDueAt;
    private int _lastSlot = -1, _replayRow = FeedLayout.Rows - 1, _fastReplayLeft;
    private int _rowsSinceLogo;
    private bool _refreshTiles, _repairTile, _streamModeChanged;
    private bool _repeatClear, _repeatLayout, _useLayoutB;
    private bool _themePending;
    private long _themeRepairAt;
    private readonly int[] _motionStep = new int[FeedLayout.Rows];
    private int _motionCursor;
    private long _motionDue;

    private bool HasQueuedChat => _rows.Count > 0 || _waiting.Count > 0;
    private bool ChatActive => _active || _demo || _manualOutput;
    private bool HasFeed => ChatActive || _poll != null;
    private long HoldUntil => Math.Max(_trainSchedule.HoldUntil, _pollSchedule.HoldUntil);
    private bool HasCommand => _repeatClear || _repeatLayout || _themePending;
    private bool NeedsLayoutRefresh => _slider.AnyActive || _attachment.Active;

    private int NextIntervalMs()
    {
        if (HasCommand) return OscTiming.CommandRepeatMs;
        bool fast = HasQueuedChat || _fastReplayLeft > 0 || _stream.Pending || _refreshTiles || _pollFeed.Pending;
        int interval = OscTiming.RowIntervalMs(_rowsPerSecond, fast, _lastSlot >= ChatPackets.LayoutA);
        if (!fast && _lastSlot < ChatPackets.LayoutA && _stream.HasMotion)
            interval = Math.Min(interval, Math.Max(200, OscTiming.RowIntervalMs(_rowsPerSecond, true, false)));
        return fast ? interval + _feedback.ExtraDelay(Environment.TickCount64) : interval;
    }

    // Monotonic deadlines pace the avatar. Wall-clock time is only for
    // comparing the expiration timestamps supplied by the live services.
    private void ScheduleNext()
    {
        bool chat = HasCommand || HasFeed || _pollFeed.Pending;
        if (_closing || (!chat && !NeedsLayoutRefresh && _trainSchedule.DueAt == long.MaxValue))
        {
            _clock.Stop();
            return;
        }
        long feedDueAt = chat ? _lastSentAt + NextIntervalMs() : NeedsLayoutRefresh ? _themeRepairAt : long.MaxValue;
        // A repeated clear or layout belongs to the command already in flight.
        long hold = _repeatClear || _repeatLayout ? 0 : HoldUntil;
        long due = OscTiming.NextDeadline(_lastSentAt, feedDueAt, _trainSchedule.DueAt, hold);
        if (_clock.IsRunning && _timerDueAt == due) return;
        _clock.Stop();
        _timerDueAt = due;
        _clock.Interval = TimeSpan.FromMilliseconds(Math.Clamp(due - Environment.TickCount64, 1L, OscTiming.RemoteSampleMs));
        _clock.Start();
    }

    private void RestartReplay()
    {
        _replayRow = FeedLayout.Rows - 1;
        _fastReplayLeft = FeedLayout.Rows;
    }

    private int NextReplaySlot()
    {
        int slot = _pollFeed.WireAt(_history, _replayRow);
        _replayRow = (_replayRow + FeedLayout.Rows - 1) % FeedLayout.Rows;
        return slot;
    }

    // Send at most one update per tick. The avatar samples a shared set of
    // parameters, so a second write in the same interval could erase the first.
    private void Tick()
    {
        _clock.Stop();
        if (Environment.TickCount64 < _timerDueAt) { ScheduleNext(); return; }
        if (_repeatClear)
        {
            _repeatClear = false;
            SendRow(ChatPackets.ClearSlot);
            return;
        }
        if (_repeatLayout)
        {
            _repeatLayout = false;
            SendLayout();
            return;
        }
        long now = Environment.TickCount64;
        if (_poll != null && DateTimeOffset.UtcNow >= _poll.HideAt) SetPoll(null);
        if (_trainSchedule.Current != null && DateTimeOffset.UtcNow >= _trainSchedule.Current.ExpiresAt) SetTrain(null);
        if (now >= _trainSchedule.DueAt && now - _lastSentAt >= OscTiming.CommandRepeatMs)
        {
            SendScheduledTrain(now);
            return;
        }

        bool busy = HasQueuedChat;
        if (_pendingBurst is { } alert)
        {
            _pendingBurst = null;
            Celebrate(alert);
            return;
        }
        if (_themePending || (now >= _themeRepairAt && (HasFeed || _trainSchedule.Current != null || NeedsLayoutRefresh)))
        {
            SendLayout();
            return;
        }
        if (TrySendPollRow(now, busy)) return;
        if (!HasFeed)
        {
            ScheduleNext();
            return;
        }

        if (!busy && _feedback.TakeRepair(_lastSlot) is int repair)
        {
            SendRow(repair, repair: true);
            return;
        }
        if (TryRefreshArtwork(busy) || (!busy && TrySendMotion(now)) || TrySendTile(busy)) return;
        SendChatOrReplay();
    }

    // At most one extra row every 400 ms. Leave room for normal history
    // replay and never delay a queued message, portrait or new tile.
    private bool TrySendMotion(long now)
    {
        if (now < _motionDue || _stream.Pending || !_stream.HasMotion) return false;
        for (int i = 0; i < FeedLayout.Rows; i++)
        {
            int wire = _motionCursor;
            _motionCursor = (wire + 1) % FeedLayout.Rows;
            if (wire == _lastSlot || wire < _pollFeed.Rows.Length) continue;
            int phase = (_motionStep[wire] + 1) % 6;
            var row = _pollFeed.Read(_history, wire).row;
            var glyphs = _stream.FrameGlyphs(row, phase, out bool animated);
            if (!animated) continue;
            _motionStep[wire] = phase;
            _motionDue = now + Math.Max(400, 2 * OscTiming.RowIntervalMs(_rowsPerSecond, true, false));
            SendRow(wire, frameGlyphs: glyphs);
            return true;
        }
        return false;
    }

    private void SendScheduledTrain(long now)
    {
        TrySendTrain(_trainSchedule.Current);
        int slot = _trainSchedule.Current == null ? ChatPackets.TrainEnd : ChatPackets.TrainActive;
        _trainSchedule.Sent(now, ChatActive);
        RecordTransmission(slot, now);
    }

    private bool TrySendPollRow(long now, bool busy)
    {
        if (_pollSchedule.TakeUpdateTurn(_pollFeed.Pending, busy))
        {
            SendRow(_pollFeed.Next());
            return true;
        }

        if (_poll == null || _pollFeed.Pending) return false;
        if (_pollSchedule.TakeRepairRow(now, _pollFeed.Rows.Length) is not int row) return false;
        SendRow(row);
        return true;
    }

    private bool TryRefreshArtwork(bool busy)
    {
        // Finish a wrapped message before changing its glyph widths. Ordinary
        // image downloads wait for idle time, but a quality change need not.
        bool modeChanged = _streamModeChanged && _rows.Count == 0;
        bool artworkReady = !modeChanged && !busy && (_refreshTiles || _stream.TakeSlotRetry());
        if (!modeChanged && !artworkReady) return false;

        _refreshTiles = false;
        _streamModeChanged = false;
        if (!_history.RefreshArtwork(RefreshPost, WrapPost)) return false;

        _pollFeed.RefreshMapping(_history, true);
        RestartReplay();
        _repeatLayout = true;
        SendLayout();
        Preview();
        return true;
    }

    private bool TrySendTile(bool busy)
    {
        // Guarantee progress for platform icons during fast chat. Custom emotes
        // and repairs use only idle slots and alternate with history replay.
        var tile = !busy || _rowsSinceLogo >= RowsPerLogoPacket ? _stream.NextPlatform() : null;
        if (tile == null && !busy && (_fastReplayLeft == 0 || _repairTile) && (_stream.Pending || _repairTile))
            tile = _stream.Next(!_stream.Pending);
        if (tile == null)
        {
            _repairTile = true;
            return false;
        }

        // Repeated slot values do not reliably trigger the avatar receiver.
        if (_lastSlot == tile.DispatchKey)
        {
            SendRow(NextReplaySlot());
            return true;
        }

        if (TrySend(ChatPackets.Artwork(tile))) _stream.Sent(tile);
        _rowsSinceLogo = 0;
        _repairTile = false;
        RecordTransmission(tile.DispatchKey, Environment.TickCount64);
        return true;
    }

    private void SendChatOrReplay()
    {
        if (_rows.Count == 0 && _waiting.TryDequeue(out var next))
        {
            var message = next.Format();
            if (next.Output == AlertOutput.Particles)
            {
                Celebrate(message);
                Preview();
                return;
            }
            _platformIcons.Prepare(message);
            _current = message;
            _currentParticles = next.Output.HasFlag(AlertOutput.Particles);
            _rows = new Queue<FeedRow>(WrapPost(_current, _history.Latest?.Origin ?? ""));
        }
        if (_rows.Count > 0)
        {
            // The avatar latches on a slot change. An idle replay may just have selected our next write slot.
            int first = _pollFeed.Rows.Length;
            if (_lastSlot == _pollFeed.WireAt(_history, first)) { SendRow(_pollFeed.WireAt(_history, first + 1)); return; }
            RestartReplay();
            _history.Append(_rows.Dequeue(), _current);
            if (_rowsSinceLogo < RowsPerLogoPacket) _rowsSinceLogo++;
            // Celebrate only after the announcement is readable. History replay,
            // artwork refreshes and moderation never enqueue another burst.
            if (_rows.Count == 0 && _currentParticles) _pendingBurst = _current;
            _pollFeed.RefreshMapping(_history);
            SendRow(_pollFeed.WireAt(_history, FeedLayout.Rows - 1));
            Preview();
        }
        else
        {
            int slot = NextReplaySlot();
            if (slot == _lastSlot) slot = NextReplaySlot();
            if (_fastReplayLeft > 0) _fastReplayLeft--;
            SendRow(slot);
        }
    }
}

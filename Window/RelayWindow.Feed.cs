using Microsoft.UI.Xaml;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private readonly FeedHistory _history = new(FeedLayout.Wrap(new("ChatAvi", "Waiting for chat", "#AA77FF", "")).First());
    private readonly FeedPreview _preview;
    private readonly StreamedEmotes _stream;
    private readonly PlatformIcons _platformIcons;
    // Artwork can finish after a post is shown. A weak key lets scrolled-off
    // posts and their formatters be collected without a second history list.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChatMessage, Func<ChatMessage>> _live = new();
    private readonly PendingPosts _waiting = new();
    private int _skipped;

    // One post can occupy multiple OSC ticks. Keep its rows together so a
    // deletion can cancel both the displayed part and the unsent tail.
    private Queue<FeedRow> _rows = new();
    private ChatMessage? _current;
    private bool _currentParticles;
    private ChatMessage? _pendingBurst;

    private void Enqueue(ChatMessage message) =>
        QueuePost(new LivePost(message.Channel, message.Id, message.UserId, message.SentAt, () => message,
            message.Burst != SupportBurst.None, _alerts.For(message.Burst)));

    private void QueuePost(LivePost post)
    {
        if (_closing || post.Output == AlertOutput.Off || _lobby?.Paused(post.Channel) == true) return;
        if (_waiting.IsFull) _skipped++;
        if (_waiting.TryEnqueue(post) && _waiting.Count == 1) ScheduleNext();
    }

    private bool RefreshPost(ChatMessage post) => _live.TryGetValue(post, out var format) && post.RefreshArtwork(format());

    private IEnumerable<FeedRow> WrapPost(ChatMessage post, string previousOrigin) =>
        FeedLayout.Wrap(post, _preview.Theme, previousOrigin);

    private void ReformatHistory()
    {
        // A message whose first line has arrived is rebuilt in full. A post still
        // waiting for its first wire slot belongs exclusively to the send queue.
        if (_current != null && _rows.Count > 0)
        {
            _rows.Clear();
            if (_history.Latest != _current)
                _rows = new Queue<FeedRow>(WrapPost(_current, _history.Latest?.Origin ?? ""));
        }
        if (!_history.RefreshArtwork(_ => true, WrapPost)) return;
        _pollFeed.RefreshMapping(_history);
        _pollFeed.RepaintChat(_history);
        Preview();
    }

    private bool UsesTile(int slot)
    {
        if (_trainSchedule.Current != null && _passengers.Seats.Contains(slot)) return true;
        foreach (var row in _history.Lines.Concat(_rows))
            for (int i = 0; i + 1 < row.Glyphs.Length; i++)
            {
                var bank = row.Glyphs[i];
                if (ChatArtwork.IsBank(bank) && ChatArtwork.Decode(bank, row.Glyphs[++i]) == slot) return true;
                if (FeedLayout.IsDrawingBank(bank)) i++;
            }
        return false;
    }

    private void Moderate(ChatRemoval removal) => Moderate(removal, send: true);

    private void Moderate(ChatRemoval removal, bool send)
    {
        if (removal == ChatRemoval.Room) { ResetFeed(); return; }
        _waiting.Remove(removal);
        if (_current != null && removal.Matches(_current))
        {
            _pendingBurst = null;
            _current = null;
            _rows.Clear();
        }
        if (_history.Remove(removal))
        {
            if (_preview.Theme == ChatTheme.ChannelTabs) ReformatHistory();
            _pollFeed.RefreshMapping(_history, true);
            RestartReplay();
            if (send)
            {
                _repeatLayout = true;
                SendLayout();
            }
        }
        Preview();
    }

    private void Celebrate(ChatMessage alert)
    {
        _preview.Celebrate(alert.Burst, alert.BurstSlot);
        SendLayout(alert);
    }

    private void SendLayout(ChatMessage? alert = null)
    {
        // A release can arrive while a previous layout is waiting for its second
        // slot. That send carries the new theme for the first time, so repeat it too.
        _repeatLayout |= _themePending;
        _themePending = false;
        _themeRepairAt = Environment.TickCount64 + LayoutRepairMs;
        _useLayoutB = !_useLayoutB;
        SendRow(_useLayoutB ? ChatPackets.LayoutB : ChatPackets.LayoutA, alert);
    }

    private void ResetFeed()
    {
        _preview.Celebrate(SupportBurst.None);
        _pendingBurst = null;
        _manualOutput = false;
        _trainSchedule.FeedCleared(Environment.TickCount64);
        _waiting.Clear();
        _rows.Clear();
        _current = null;
        _repeatLayout = false;
        _history.Clear();
        _pollFeed.RefreshMapping(_history);
        if (_poll != null) _pollFeed.RepaintAll();
        _replayRow = FeedLayout.Rows - 1;
        _fastReplayLeft = 0;
        _skipped = 0;
        _repeatClear = true;
        _themePending = true;
        SendRow(ChatPackets.ClearSlot);
        Preview();
    }

    private void Preview()
    {
        if (_platformIcons.Refresh(_history, _rows.Count > 0 ? _current : null, WrapPost))
        {
            _pollFeed.RefreshMapping(_history);
            _pollFeed.RepaintChat(_history);
            _themePending = true;
            ScheduleNext();
        }
        if (_trainSchedule.Current != null && _passengers.Update(_session == null ? SelectedRoom : _channels.FirstOrDefault() ?? SelectedRoom, _history))
        {
            _trainSchedule.PassengersChanged(Environment.TickCount64);
            ScheduleNext();
        }
        EmptyPreview.Visibility = VisibleIf(_history.Lines.All(row => row == FeedRow.Blank) &&
            _waiting.Count == 0 && _rows.Count == 0 && _trainSchedule.Current == null && _poll == null);
        _preview.Invalidate();
        var status = new List<string>();
        if (_trainSchedule.Current != null) status.Add($"Train level {_trainSchedule.Current.Level} · {_trainSchedule.Current.Progress:P0}");
        if (_rows.Count > 0) status.Add($"{_rows.Count} more lines in this message");
        if (_waiting.Count > 0) status.Add($"{_waiting.Count} queued · oldest {_waiting.WaitSeconds:0.0} s");
        if (_skipped > 0) status.Add($"{_skipped} skipped");
        ShowQueueStatus(string.Join("   ·   ", status));
    }

    private void ShowQueueStatus(string status)
    {
        _queueStatus.Text = status;
        _queueStatus.Visibility = VisibleIf(status.Length > 0);
    }
}

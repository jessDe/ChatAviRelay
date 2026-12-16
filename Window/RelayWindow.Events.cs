using System.Globalization;
using Microsoft.UI.Xaml;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private CancellationTokenSource? _viewerSession;
    private Task _viewerTask = Task.CompletedTask;
    private readonly PollFeed _pollFeed = new();
    private TwitchPoll? _poll;
    private readonly PollSchedule _pollSchedule = new();
    private readonly TrainPassengers _passengers = new();
    private readonly TrainSchedule _trainSchedule = new();

    private void BindEventTests()
    {
        PollOptions.Text = "The arcade\nThe aquarium\nThe moon";
        PollTestButton.Click += (_, _) => TestPoll();
        PollVoteButton.Click += (_, _) =>
        {
            if (_session != null || _poll == null || _poll.Final || PollVoteChoice.SelectedIndex < 0) return;
            var votes = (long[])_poll.Votes.Clone();
            votes[PollVoteChoice.SelectedIndex]++;
            SetPoll(new TwitchPoll(_poll.Id, _poll.Title, _poll.Choices, votes, _poll.HideAt));
        };
        TrainTestButton.Click += (_, _) =>
        {
            if (_session != null) return;
            SetTrain(_trainSchedule.Current == null ? new HypeTrainStatus(1, .25, DateTimeOffset.UtcNow.AddMinutes(5)) : null);
        };
        AdvanceTrainButton.Click += (_, _) =>
        {
            if (_session != null || _trainSchedule.Current == null) return;
            double progress = _trainSchedule.Current.Progress + .25;
            SetTrain(new HypeTrainStatus(_trainSchedule.Current.Level + (progress >= 1 ? 1 : 0), progress % 1, DateTimeOffset.UtcNow.AddMinutes(5)));
        };
    }

    private void SwitchViewerPages(string channel, CancellationToken session)
    {
        _viewerSession?.Cancel();
        _viewerSession?.Dispose();
        _viewerSession = CancellationTokenSource.CreateLinkedTokenSource(session);
        SetPoll(null);
        SetTrain(null);
        _viewerTask = RunViewerPages(_viewerTask, channel, _viewerSession.Token);
    }

    private async Task RunViewerPages(Task previous, string channel, CancellationToken stop)
    {
        // Let the old WebViews leave their hosts before attaching the new pair.
        await previous;
        if (stop.IsCancellationRequested) return;
        try { await WatchViewerPages(channel, stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { if (!_closing && !stop.IsCancellationRequested) _status.Text = "Viewer pages unavailable. " + ex.Message; }
    }

    private Task WatchViewerPages(string channel, CancellationToken stop)
    {
        string prefix = "https://www.twitch.tv/popout/" + channel + "/";
        var poll = new ViewerEventPage(PollBrowserHost, _paths.ViewerPages, new Uri(prefix + "poll"),
            info => ViewerPollStatus.Text = "Poll · " + info);
        var train = new ViewerEventPage(TrainBrowserHost, _paths.ViewerPages, new Uri(prefix + "chat"),
            info => ViewerTrainStatus.Text = "Hype Train · " + info);
        string? finishedPoll = null;
        void ReadPoll(ViewerEventPage.Snapshot? sample, bool fromChat)
        {
            if (sample == null) { SetPoll(null); return; }
            if (sample.Id == null || sample.Title == null || sample.Choices is not { Length: >= 2 and <= 5 } choices) return;
            var votes = sample.Votes;
            var percentages = sample.Percentages;
            if ((votes == null && percentages == null) || (votes != null && votes.Length != choices.Length) ||
                (percentages != null && percentages.Length != choices.Length)) return;
            var current = _poll?.Id == sample.Id ? _poll : null;
            bool final = sample.State == "final";
            // The chat card supplements the open poll. Either page can still show an old result.
            if ((fromChat && current == null) || (!final && sample.Id == finishedPoll)) return;
            if (final && current == null) { SetPoll(null); return; }
            if (current != null)
            {
                long total = votes?.Sum() ?? 0, previous = current.Votes.Sum();
                bool hadResults = Enumerable.Range(0, current.Choices.Length).Any(i => current.Percent(i) > 0);
                bool hasResults = total > 0 || percentages?.Any(p => p > 0) == true;
                if (!final && fromChat && total <= previous && (hadResults || !hasResults)) return;
                if ((votes != null && total < previous) || (hadResults && !hasResults))
                {
                    if (!final || current.Final) return;
                    choices = current.Choices;
                    votes = current.Votes;
                    percentages = Enumerable.Range(0, choices.Length).Select(current.Percent).ToArray();
                }
            }
            if (final) finishedPoll = sample.Id;
            var hideAt = final ? (current!.Final ? current.HideAt : DateTimeOffset.UtcNow.AddSeconds(15)) : DateTimeOffset.MaxValue;
            var next = new TwitchPoll(sample.Id, sample.Title, choices, votes ?? new long[choices.Length], hideAt, final, percentages);
            if (current != null && current.Final == final && current.Choices.SequenceEqual(choices) &&
                current.Votes.SequenceEqual(next.Votes) && Enumerable.Range(0, choices.Length).All(i => current.Percent(i) == next.Percent(i))) return;
            SetPoll(next);
        }
        return Task.WhenAll(poll.Watch(sample => ReadPoll(sample, false), stop),
            train.Watch(sample => SetTrain(sample == null ? null :
                new HypeTrainStatus(sample.Level, sample.Progress, DateTimeOffset.MaxValue)), stop,
                card => ReadPoll(card, true)));
    }

    private void SetTrain(HypeTrainStatus? status)
    {
        if (_closing) return;
        if (status != null && _channels.Count > 0 && _lobby?.Paused(_channels[0]) == true) return;
        if (status != null && status.ExpiresAt <= DateTimeOffset.UtcNow) status = null;
        if (!_trainSchedule.Update(status, Environment.TickCount64)) return;

        _preview.Train = status;
        _preview.TrainSeats = _passengers.Seats;
        TrainTestButton.Content = status == null ? "Start test train" : "End test train";
        AdvanceTrainButton.Visibility = VisibleIf(_session == null && status != null);
        Preview();
        ScheduleNext();
    }

    private void TestPoll()
    {
        if (_session != null) return;
        if (_poll != null)
        {
            SetPoll(_poll.Final ? null : new TwitchPoll(_poll.Id, _poll.Title, _poll.Choices, _poll.Votes, DateTimeOffset.UtcNow.AddSeconds(15), true));
            return;
        }
        string title = PollQuestion.Text.Trim();
        string[] choices = PollOptions.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (title.Length == 0 || choices.Length is < 2 or > 5 || choices.Any(c => new StringInfo(c).LengthInTextElements > 25))
        {
            _status.Text = "Enter a question and 2–5 choices of up to 25 characters each.";
            return;
        }
        _manualOutput = true;
        _status.Text = "Offline OSC active.";
        SetPoll(new TwitchPoll(Guid.NewGuid().ToString("N"), title, choices, new long[choices.Length], DateTimeOffset.UtcNow.AddMinutes(5)));
    }

    private void SetPoll(TwitchPoll? poll)
    {
        if (_closing) return;
        if (poll != null && _channels.Count > 0 && _lobby?.Paused(_channels[0]) == true) return;
        if (poll != null && poll.HideAt <= DateTimeOffset.UtcNow) poll = null;
        if (poll == null && _poll == null) return;
        bool newPoll = poll != null && poll.Id != _poll?.Id;
        if (newPoll) _pollSchedule.Started(Environment.TickCount64);
        if (poll == null) _pollSchedule.Closed();
        _poll = poll;
        _pollFeed.Update(_history, poll);
        bool canVote = _session == null && poll != null && !poll.Final;
        PollQuestion.IsEnabled = PollOptions.IsEnabled = poll == null;
        PollTestButton.Content = poll == null ? "Start test poll" : poll.Final ? "Hide results" : "Finish poll";
        PollVoteChoice.Visibility = PollVoteButton.Visibility = VisibleIf(canVote);
        if (newPoll && canVote) { PollVoteChoice.ItemsSource = poll!.Choices; PollVoteChoice.SelectedIndex = 0; }
        Preview();
        ScheduleNext();
    }
}

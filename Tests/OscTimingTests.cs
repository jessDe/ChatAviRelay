using NUnit.Framework;

namespace ChatAvi;

internal sealed class OscTimingTests
{
    [TestCase(4, true, false, 250)]
    [TestCase(12, true, false, 84)]
    [TestCase(2000, true, false, 1)]
    [TestCase(12, false, false, 1000)]
    [TestCase(12, true, true, 1000)]
    public void RowsRespectConfiguredSpeedAndCommandHolds(int speed, bool work, bool command, int expected)
    {
        Assert.That(OscTiming.RowIntervalMs(speed, work, command), Is.EqualTo(expected));
    }

    [TestCase(1100, 1300, 0, 1100)]
    [TestCase(1400, 1100, 0, 1250)]
    [TestCase(1400, 1300, 1700, 1700)]
    [TestCase(long.MaxValue, 1800, 0, 1800)]
    [TestCase(1100, long.MaxValue, 0, 1100)]
    public void DeadlinesHonorTrainSpacingAndRemoteSampling(long feed, long train, long hold, long expected)
    {
        Assert.That(OscTiming.NextDeadline(1000, feed, train, hold), Is.EqualTo(expected));
    }

    [Test]
    public void PollAllowsChatToAlternateButCanDrainWhenIdle()
    {
        var schedule = new PollSchedule();
        Assert.That(schedule.TakeUpdateTurn(true, true), Is.True);
        Assert.That(schedule.TakeUpdateTurn(true, true), Is.False);
        Assert.That(schedule.TakeUpdateTurn(true, true), Is.True);
        Assert.That(schedule.TakeUpdateTurn(true, false), Is.True);
        Assert.That(schedule.TakeUpdateTurn(false, false), Is.False);
        Assert.That(schedule.TakeUpdateTurn(true, true), Is.True);
    }

    [Test]
    public void PollRepairsCycleAndRestartWithNewQuestion()
    {
        var schedule = new PollSchedule();
        schedule.Started(1000);
        Assert.That(schedule.TakeRepairRow(3499, 2), Is.Null);
        Assert.That(schedule.TakeRepairRow(3500, 2), Is.Zero);
        Assert.That(schedule.HoldUntil, Is.EqualTo(4500));
        Assert.That(schedule.TakeRepairRow(6600, 2), Is.EqualTo(1));
        Assert.That(schedule.TakeRepairRow(9700, 2), Is.Zero);
        schedule.Closed();
        Assert.That(schedule.HoldUntil, Is.Zero);
        schedule.Started(9800);
        Assert.That(schedule.TakeRepairRow(12300, 0), Is.Null);
        Assert.That(schedule.TakeRepairRow(12300, 5), Is.Zero);
    }
}

internal sealed class TrainScheduleTests
{
    private static HypeTrainStatus Train(double progress) => new(1, progress, DateTimeOffset.MaxValue);

    [Test]
    public void ProgressChangesCannotPostponeAnEarlierPassengerUpdate()
    {
        var schedule = new TrainSchedule();
        schedule.Update(Train(.25), 5000);
        Assert.That(schedule.DueAt, Is.EqualTo(5000));
        schedule.Sent(5000, chatActive: true);
        Assert.That(schedule.HoldUntil, Is.EqualTo(6000));
        Assert.That(schedule.DueAt, Is.EqualTo(9500));
        schedule.Update(Train(.5), 5100);
        Assert.That(schedule.DueAt, Is.EqualTo(6500));
        schedule.PassengersChanged(5200);
        schedule.Update(Train(.75), 5300);
        Assert.That(schedule.DueAt, Is.EqualTo(6000));
        Assert.That(schedule.Current!.Progress, Is.EqualTo(.75));
        schedule.PortChanged(5400);
        Assert.That(schedule.DueAt, Is.EqualTo(5400));
    }

    [TestCase(false, long.MaxValue)]
    [TestCase(true, 25750)]
    public void TrainEndRepeatsThreeTimesBeforeGoingIdle(bool chatActive, long nextDeadline)
    {
        var schedule = new TrainSchedule();
        schedule.Update(Train(.25), 1000);
        schedule.Sent(1000, chatActive);
        schedule.Update(null, 4000);
        Assert.That(schedule.Current, Is.Null);
        Assert.That(schedule.DueAt, Is.EqualTo(4000));
        schedule.Sent(4000, chatActive);
        schedule.FeedCleared(4100);
        Assert.That(schedule.DueAt, Is.EqualTo(4750));
        Assert.That(schedule.HoldUntil, Is.EqualTo(5000));
        schedule.Sent(5000, chatActive);
        Assert.That(schedule.DueAt, Is.EqualTo(5750));
        schedule.Sent(5750, chatActive);
        Assert.That(schedule.NeedsStop, Is.False);
        Assert.That(schedule.DueAt, Is.EqualTo(nextDeadline));
    }

    [Test]
    public void FeedResetClearsStaleTrainWithoutStoppingALiveOne()
    {
        var schedule = new TrainSchedule();
        schedule.FeedCleared(1000);
        Assert.That(schedule.DueAt, Is.EqualTo(1750));
        schedule.Update(Train(.1), 1100);
        schedule.FeedCleared(1100);
        Assert.That(schedule.DueAt, Is.EqualTo(1100));
        schedule.Sent(1100, chatActive: true);
        schedule.Sent(5600, chatActive: true);
        Assert.That(schedule.HoldUntil, Is.EqualTo(2100));
        schedule.Sent(11100, chatActive: true);
        Assert.That(schedule.HoldUntil, Is.EqualTo(12100));
    }
}

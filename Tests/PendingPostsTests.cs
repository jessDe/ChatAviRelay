using NUnit.Framework;

namespace ChatAvi;

internal sealed class PendingPostsTests
{
    private static LivePost Post(int id, bool alert = false, string room = "puck") =>
        new(room, id.ToString(), "user", DateTimeOffset.UnixEpoch.AddSeconds(id),
            () => throw new AssertionException("Queued messages must stay unformatted"), alert);

    private static IEnumerable<string> Drain(PendingPosts queue)
    {
        while (queue.TryDequeue(out var post)) yield return post.Id;
    }

    [Test]
    public void OverflowDropsOldestOrdinaryMessageWithoutReorderingAlerts()
    {
        var queue = new PendingPosts();
        for (int id = 1; id <= PendingPosts.Capacity; id++)
            queue.TryEnqueue(Post(id, alert: id % 2 == 1));

        Assert.That(queue.TryEnqueue(Post(9)), Is.True);
        Assert.That(Drain(queue), Is.EqualTo(new[] { "1", "3", "4", "5", "6", "7", "8", "9" }));
    }

    [Test]
    public void FullAlertQueueOnlyYieldsToANewerAlert()
    {
        var queue = new PendingPosts();
        for (int id = 1; id <= PendingPosts.Capacity; id++)
            queue.TryEnqueue(Post(id, alert: true));

        Assert.That(queue.TryEnqueue(Post(9)), Is.False);
        Assert.That(queue.TryEnqueue(Post(10, alert: true)), Is.True);
        Assert.That(Drain(queue), Is.EqualTo(new[] { "2", "3", "4", "5", "6", "7", "8", "10" }));
    }

    [Test]
    public void TimeoutPreservesOtherRoomsAndNewerPosts()
    {
        var queue = new PendingPosts();
        queue.TryEnqueue(Post(1));
        queue.TryEnqueue(Post(2, room: "Kick:other"));
        queue.TryEnqueue(Post(3));
        queue.TryEnqueue(Post(4));

        queue.Remove(ChatRemoval.User("user", DateTimeOffset.UnixEpoch.AddSeconds(3), "puck"));
        Assert.That(Drain(queue), Is.EqualTo(new[] { "2", "4" }));
    }
}

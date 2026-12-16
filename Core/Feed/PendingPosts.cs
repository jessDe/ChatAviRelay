namespace ChatAvi;

// Bound the backlog in whole posts, before resolving emotes or wrapping text.
// A small list lets moderation remove a post without rebuilding the queue.
internal sealed class PendingPosts
{
    internal const int Capacity = 8;
    private readonly List<LivePost> posts = new(Capacity);

    internal int Count => posts.Count;
    internal double WaitSeconds => Count == 0 ? 0 : (Environment.TickCount64 - posts[0].QueuedAt) / 1000d;
    internal bool IsFull => Count == Capacity;

    public bool TryEnqueue(LivePost post)
    {
        if (IsFull)
        {
            // Prefer a new post over the oldest ordinary message. When all
            // pending posts are alerts, only a new alert may displace one.
            int oldestChat = posts.FindIndex(static item => !item.Support);
            if (oldestChat < 0 && !post.Support) return false;
            posts.RemoveAt(Math.Max(0, oldestChat));
        }

        posts.Add(post with { QueuedAt = Environment.TickCount64 });
        return true;
    }

    public bool TryDequeue(out LivePost post)
    {
        if (Count == 0)
        {
            post = default;
            return false;
        }

        post = posts[0];
        posts.RemoveAt(0);
        return true;
    }

    public void Remove(ChatRemoval removal) =>
        posts.RemoveAll(post => removal.Matches(post.Channel, post.Id, post.UserId, post.SentAt));

    public void Clear() => posts.Clear();
}

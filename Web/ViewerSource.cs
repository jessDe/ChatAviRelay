using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace ChatAvi;

// A separate browser per channel lets the user handle consent and authentication
// directly on the platform. No cookies or login form values pass through the relay.
internal sealed class ViewerSource(ChatTarget target, Panel host, ViewerFeed feed, string profile) : IChatSource
{
    private const int PollIntervalMs = 350;
    private const int ReloadAfterMs = 90_000;
    private const int MaxBatchChars = 2_000_000;
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(20);
    private readonly string _script = ViewerReader.Script(target.Provider);
    private readonly string? _textOnly = target.Provider == ChatProviders.Fansly ? ViewerReader.Script(target.Provider, "false") : null;

    public Task Listen(ChatSink sink, CancellationToken stop)
    {
        var browser = new ViewerBrowser(host, profile, 410, RetryDelay);
        return browser.WatchAsync(
            () => sink.Status("Opening chat…"),
            core => ReadChat(core, sink, stop),
            error => sink.Status($"Retrying in {RetryDelay.TotalSeconds}s. {error.Message}"),
            stop);
    }

    private Task ReadChat(CoreWebView2 core, ChatSink sink, CancellationToken stop)
    {
        bool loadFailed = false;
        core.NavigationCompleted += (_, args) =>
            loadFailed = !args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled;
        core.Navigate(target.Page.AbsoluteUri);
        return Observe(core, sink, () => loadFailed, stop);
    }

    private async Task Observe(CoreWebView2 core, ChatSink sink, Func<bool> loadFailed, CancellationToken stop)
    {
        Uri expected = target.Page;
        long opened = Environment.TickCount64;
        long lookingSince = opened;
        int received = 0;
        string? last = null;
        void Status(string value)
        {
            if (value == last) return;
            last = value;
            sink.Status(value);
        }
        while (true)
        {
            await Task.Delay(PollIntervalMs, stop);
            if (loadFailed()) throw new IOException("Page could not load. Check the connection.");
            long now = Environment.TickCount64;
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var page) || !target.Provider.Owns(page))
            {
                Status("Select View to check sign-in or consent.");
                lookingSince = now;
                continue;
            }
            var route = target.Provider.Match(expected, page);
            if (route == ViewerPage.Other)
            {
                Status("Viewer left the channel. Reload to return.");
                lookingSince = now;
                continue;
            }
            string script = feed.StreamArt ? _script : _textOnly ?? _script;
            string json = await core.ExecuteScriptAsync(script).AsTask().WaitAsync(ScriptTimeout, stop);
            stop.ThrowIfCancellationRequested();
            // Navigation can finish during ExecuteScriptAsync. Discard results
            // from the previous page rather than assigning them to this room.
            if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var current) || current != page) continue;
            if (json.Length > MaxBatchChars) throw new InvalidDataException("Chat batch too large.");
            var batch = JsonSerializer.Deserialize<ViewerBatch>(json, ViewerReader.Json);
            // A YouTube handle first resolves to a video. Only the matching
            // live_chat page can contribute messages to this feed.
            if (route == ViewerPage.ResolveVideo && batch?.Video is string video && ChatProviders.VideoId(video))
            {
                expected = ChatProviders.YouTubeChat(video);
                core.Navigate(expected.AbsoluteUri);
                lookingSince = now;
                continue;
            }
            if (route == ViewerPage.Chat) feed.DeliverMedia(batch?.Media);
            if (route == ViewerPage.Chat && batch?.Rows is { Length: > 0 } rows)
            {
                foreach (var row in rows) if (row != null) feed.Deliver(row, sink);
                received += rows.Length;
            }
            if (route == ViewerPage.Chat && batch?.State == "ready")
            {
                Status(received > 0 ? "Reading chat" : now - opened < 20000 ? "Waiting for chat" :
                    "No messages yet. Select View to check the stream.");
                lookingSince = now;
            }
            else if (batch?.State == "action")
            {
                Status("Select View to check sign-in or consent.");
                lookingSince = now;
            }
            else
            {
                Status(batch?.State == "disabled" ? "Chat is disabled or unavailable for this stream." :
                    batch?.State == "ended" ? "Stream ended. Checking again shortly." :
                    now - lookingSince < 10000 ? "Looking for live chat…" : "No chat found. Select View or try a live link.");
                if (now - lookingSince > ReloadAfterMs)
                {
                    expected = target.Page;
                    core.Navigate(expected.AbsoluteUri);
                    lookingSince = now;
                }
            }
        }
    }
}

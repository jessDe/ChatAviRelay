using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace ChatAvi;

// Each page has an independent lifetime so a failed poll page cannot interrupt chat or the train.
internal sealed class ViewerEventPage(Panel host, string profile, Uri address, Action<string> status)
{
    private static readonly string Reader = RelayResources.ReadText("Sources.ViewerEvents.js");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Snapshot(string State, string? Id, string? Title, string[]? Choices,
        long[]? Votes, int[]? Percentages, int Level, double Progress, Snapshot? ChatPoll);

    internal Task Watch(Action<Snapshot?> update, CancellationToken stop, Action<Snapshot>? onChatPoll = null)
    {
        var retry = TimeSpan.FromSeconds(30);
        var browser = new ViewerBrowser(host, profile, 360, retry);
        return browser.WatchAsync(
            () => status("Opening Twitch…"),
            core =>
            {
                core.Navigate(address.AbsoluteUri);
                return Observe(core, update, onChatPoll, stop);
            },
            error =>
            {
                update(null);
                status($"Page unavailable. Retrying in {retry.TotalSeconds}s. {error.Message}");
            },
            stop);
    }

    private async Task Observe(CoreWebView2 core, Action<Snapshot?> update, Action<Snapshot>? onChatPoll,
        CancellationToken stop)
    {
        string? previous = null;
        long lastActive = 0, lastReady = Environment.TickCount64, refreshAt = 0, holdDuringReload = 0;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            string json = "null";
            if (Uri.TryCreate(core.Source, UriKind.Absolute, out var current) &&
                current.GetLeftPart(UriPartial.Path).TrimEnd('/') == address.GetLeftPart(UriPartial.Path))
                json = await core.ExecuteScriptAsync(Reader).AsTask().WaitAsync(TimeSpan.FromSeconds(8), stop);
            stop.ThrowIfCancellationRequested();
            var sample = JsonSerializer.Deserialize<Snapshot>(json, Json);
            long now = Environment.TickCount64;
            if (sample?.ChatPoll is { } chatPoll) onChatPoll?.Invoke(chatPoll);
            if (sample?.State is "active" or "final")
            {
                string signature = onChatPoll == null ? json : $"{sample.Level}/{sample.Progress:R}";
                if (signature != previous)
                {
                    update(sample);
                    previous = signature;
                    refreshAt = now + 15000;
                }
                // A background poll popout can keep its original vote snapshot until reloaded.
                if (onChatPoll == null && sample.State == "active" && now >= refreshAt)
                {
                    core.Reload();
                    refreshAt = now + 15000;
                    holdDuringReload = now + 8000;
                }
                lastActive = lastReady = now;
                status(sample.State == "final" ? "Poll ended" : "Reading viewer event");
            }
            else
            {
                // Brief card animations can replace the level meter between updates.
                long grace = sample?.State == "transition" ? 15000 : 3500;
                if (previous != null && now >= holdDuringReload && now - lastActive >= grace)
                {
                    update(null);
                    previous = null;
                }
                if (sample?.State is "idle" or "consent" or "transition") lastReady = now;
                status(sample?.State switch {
                    "idle" => "Waiting for event",
                    "consent" => "Cookie choices available under Show Twitch pages",
                    "transition" => "Reading train banner",
                    "unreadable" => "Twitch panel could not be read",
                    "unavailable" => "Twitch page unavailable",
                    _ => "Loading Twitch page…"
                });
                if (now - lastReady > 60000) throw new IOException("Twitch's viewer page did not become ready.");
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stop);
        }
    }
}

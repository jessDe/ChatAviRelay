# Adding a live chat source

The relay owns one outgoing queue, theme layout, emote cache and OSC sender. A source contributes posts, moderation and status through `ChatSink`. Only the Windows relay needs rebuilding for another reader that uses these messages.

## Follow a message through the relay

1. [Channels](../../Window/RelayWindow.Channels.cs) parses the input and updates the saved room list. [Sources](../../Window/RelayWindow.Sources.cs) manages each viewer and its lifetime. [Twitch](../../Window/RelayWindow.Twitch.cs) shares one EventSub connection across Twitch rooms.
2. A reader hands a [LivePost](LiveChat.cs) to the room’s sink. Its formatter runs when the post reaches the front of [PendingPosts](../Feed/PendingPosts.cs). This avoids fetching emotes for posts dropped during a busy chat.
3. [The scheduler](../../Window/RelayWindow.Scheduler.cs) adds the platform prefix before wrapping. Each tick can send one OSC update. Polls, train state, chat rows and artwork share that time, so route new recurring updates through the scheduler.
4. [The feed](../../Window/RelayWindow.Feed.cs) tracks each row’s original message. A moderation event must reach pending posts, the partly sent message and displayed history. Replaying a row must never trigger the original alert particles again.

[Settings](../../Window/RelayWindow.Settings.cs) restores rooms before the window binds change handlers. [RelaySettings](../Settings/RelaySettings.cs) reads older channel lists and [RelaySettingsStore](../Storage/RelaySettingsStore.cs) merges history and replaces the settings file under a shared lock. [Offline tools](../../Window/RelayWindow.Offline.cs) use the same outgoing queue as live posts. [Events](../../Window/RelayWindow.Events.cs) manages the poll and train previews and their Twitch viewer pages.

## Change OSC timing

[OscTiming](../Osc/OscTiming.cs) calculates the next deadline in monotonic milliseconds. [PollSchedule](../Feed/PollSchedule.cs) alternates poll rows with queued chat and cycles through the rows a late viewer may have missed. [TrainSchedule](../Feed/TrainSchedule.cs) groups progress changes, sends passenger updates and repeats stop signals. Each takes timestamps as input, so [the timing tests](../../Tests/OscTimingTests.cs) can exercise long streams without waiting for real time to pass.

## Add a viewer platform

1. In `LiveChat.cs`, define a `ChatProvider` and add it to `ChatProviders.All`. The relay generates a sidebar entry, input and channel list from this registry. To use a custom sidebar icon, add a DataTemplate resource named `<Name>Icon` containing a PathIcon in `RelayWindow.xaml`. Keep its name stable because saved keys use `Name:address`. Add a 16×16 tile for the provider tag in `PlatformIcons.Pixels` to replace the text fallback in mixed chat. Supply a short avatar tag, example, exact HTTPS hosts, link parser, address validator and canonical viewer URL builder. Drop tracking parameters. By default only the exact host and path are read. Supply a route matcher for query-based room identity.
2. Add `<Name>.js` beside `Reader.js`. The builds embed these files automatically. Return an object expression like the one in `TikTok.js`. Use a selector that matches each post once and a readiness selector specific to the chat. The script runs in the main document of a single WebView2 instance.
3. Implement `id(element)` using the message ID when available. Return null for anonymous rows. Implement `read(element, parts, after)` returning a name element, an array of parts from the message body, and optionally a user ID and highlight flag. Return nothing for non-chat elements. For recognized deletion markers implement `deleted(element)`. Never treat removal of a virtualized row as moderation.
4. If needed, approve the platform’s image CDN in `ViewerReader.Image` and add rejection tests for unrelated hosts. The shared observer caps each batch, and `ViewerFeed` scopes message IDs, filters bots and defers emote lookup until the post reaches the OSC queue.
5. Add URL, persistence and isolation cases to `Tests/LiveSourceTests.cs`. Add a sample post containing a name, text and image to `Tests/ViewerReaders.html`. Use synthetic data.

## Add an API or socket source

Implement `IChatSource.Listen(ChatSink, CancellationToken)`. See `TwitchSource.cs` for multiplexed chat, deferred formatting and support alerts. Register the source with the relay session code in `RelayWindow.Sources.cs`, including any platform-specific authentication and settings. The default viewer path applies to site readers.

Deliver on the UI dispatcher, pass the session token to network operations and release resources when canceled. Wrap the sink with `Until(token)` to ignore late callbacks. Give each room a stable key and use it in the formatted message, queue entry and moderation events. Keep per-room clears scoped to that key.

## Run checks

From the repository root, run `dotnet test Tests/RelayTests.csproj -c Release`. To test the actual embedded reader scripts locally, run `python -m http.server 8765 --bind 127.0.0.1` from the same directory, then open [the browser tests](http://127.0.0.1:8765/Tests/ViewerReaders.html). Stop the server after the tests. The page uses local fixtures and reports a result for each platform. Verify the site separately using a stream with visible chat.

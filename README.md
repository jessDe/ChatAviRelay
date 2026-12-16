<p align="center">
  <img src="Relay.svg" width="72" height="72" alt="">
</p>

<h1 align="center">ChatAvi Relay</h1>

<p align="center">
  Bring Twitch, YouTube, Kick, TikTok and Fansly chat into one feed on your VRChat avatar.
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="#live-chat">Live chat</a> ·
  <a href="#avatar-controls">Avatar controls</a> ·
  <a href="#troubleshooting">Troubleshooting</a> ·
  <a href="#build-from-source">Build from source</a>
</p>

![ChatAvi Relay showing the offline message composer and a sample chat with badges, emotes and a Hype Train](docs/images/relay.png)

ChatAvi Relay runs on **Windows x64**. It sends messages to a compatible **ChatAvi avatar** over Open Sound Control (OSC). The avatar is distributed separately. You can try the desktop preview without VRChat or a streaming account.

## Quick start

1. Open **Releases** on this repository and download `ChatAvi-Relay-win-x64.zip`. Extract it to a writable folder and run `ChatAvi Relay.exe`.
2. Open **Offline test → Message** and click **Send example**. Check **Avatar preview** on the right. To try your own message, type it, choose **Pick emote** and press **Ctrl+Enter**.
3. In VRChat, wear your ChatAvi avatar. Open the Action Menu and select **Options → OSC → Enabled**.
4. Click **Play sample chat** and check a VRChat mirror. Click **Stop sample chat** when you’re ready to connect.

> [!NOTE]
> Offline tests send to the preview and VRChat only. They never post to a live channel or spend Bits. People who can see your avatar can see the test messages.

## Run the relay on a second PC

1. On the relay PC, open **Settings → OSC connection**. Enter the VRChat PC’s IPv4 address under **VRChat IP address**, keep **OSC send port** at `9000` unless customized, and choose **Apply**. The relay saves one destination. Use `localhost` to switch back.
2. To sync avatar controls back to the relay, set **OSC receive port** manually. The usual value is `9001`. Copy the [OSC launch option](https://docs.vrchat.com/docs/osc-overview) shown in Settings to the VRChat PC’s launch options and restart VRChat. The middle address is the relay PC. Set the receive port to `0` for send only.
3. Enable OSC in VRChat and try **Offline test**. If the avatar stays blank, check that the VRChat PC allows incoming UDP on the send port. For controls, the relay PC needs incoming UDP on the receive port from the configured VRChat address. Use a trusted network.

Automatic return-port detection uses local VRChat logs and resumes when you switch back to localhost.

## Live chat

Twitch is enabled on first launch. Open **Modules** to turn on other platforms. Each enabled platform gets a sidebar tab.

| Platform | What to enter |
| --- | --- |
| Twitch | Channel login, stream link or a live channel from your follows |
| YouTube | Video link, video ID or `@handle` |
| Kick | Channel login or stream link |
| TikTok | `@handle` or LIVE link |
| Fansly | Creator name, live link or chatroom URL |

Open a platform, enter a channel and click **Add**. For your first Twitch connection, click **Connect** and sign in. You can add or remove channels while connected. Turning a module off disconnects its channels and keeps the list for next time.

**Settings → Connect automatically** is on by default. Opening the relay starts saved chats for enabled modules and any configured VRCX discovery. If you have no saved channels, adding the first one starts chat. Twitch needs a saved sign-in for automatic startup.

**Disconnect** pauses automatic connections until you reconnect or restart the relay. Turn off **Connect automatically** to start manually every time. Changing the switch to off leaves any active chats running.

When channels from multiple platforms are configured, each message gets a platform icon. Twitch channel portraits distinguish rooms in multichat and Shared Chat.

### Twitch

- **Sign-in.** Follow the activation prompt with your own Twitch account. Grant follow access to pick from your live follows. The relay remembers your sign-in on this PC.
- **Polls and Hype Trains.** These follow the **first Twitch channel** in your list. The default viewer-page mode reads what Twitch shows viewers, so the broadcaster doesn’t need to sign in. Choose **Watch events only** to show the panels without connecting to Twitch chat.
- **Bits and subscriptions.** Choose **Message**, **Particles**, both or neither for each alert type. Try them in **Offline test → Alert**. The **Poll** and **Train** tabs let you simulate votes and advance the train.
- **Moderation.** Deleting a Twitch message removes all its wrapped lines. A timeout or ban removes that user’s earlier posts in the affected channel. Other messages stay in order.

### Other platforms

The relay reads chat from embedded browser pages using Microsoft Edge WebView2. Click **View** beside a channel to handle sign-in, consent or age checks. Readers depend on the platform’s page layout and can break when a site changes. Only relay chats you have permission to share.

### Fansly sign-in

Enable **Fansly** in **Modules**, then choose a **Chat source** under **Fansly account**. Only share chats you have permission to display on your avatar.

- **In app** — Click **Sign in here**, sign in on Fansly, then click **Done**. Manually added rooms share this sign-in while the session is valid.
- **Signed-in browser tab** — Use an existing Chrome or Edge session on the same PC. **Open in browser** opens Fansly for sign-in. Follow the steps below to share the selected chat.

1. Click **Get browser extension**. In `chrome://extensions` or `edge://extensions`, enable **Developer mode**, click **Load unpacked** and select the **FanslyBrowser** folder that opened. This is a one-time setup.
2. Add the creator or chatroom in the relay and connect. Click **Open** beside the room, or use the matching live tab in your signed-in browser.
3. Click **Copy room code** in the relay. On that live tab, click the **ChatAvi** extension, paste the code and click **Start sharing**. Keep the tab and sharing window open. Repeat for each room and after reconnecting.

The extension sends chat names, text, message identifiers and enabled chat artwork to the local relay. Your login and image URLs stay in the browser. Click **Stop sharing** or close the sharing window to stop. VRCX discovery and automatic rooms always use a separate guest profile.

**Upgrading from extension 1.0** — Click **Get browser extension** again, reload ChatAvi on the browser’s Extensions page, then reopen the sharing window. Version 1.1 adds artwork with the same permissions.

## Avatar controls

Drag the divider next to **Avatar preview** to resize it. The relay remembers the width beside the controls and the height below them separately. Double-click the divider to reset the current layout. You can also focus it with **Tab**, resize with the arrow keys and reset with **Home**. This only changes the desktop preview.

Click **Switch to ChatAvi** in the bottom bar on any page to request the public avatar. [VRChat allows switching](https://docs.vrchat.com/docs/vrchat-202512) to avatars in your favorites, recents or uploads.

The bar shows whether VRChat is running on this PC, which avatar it last confirmed and whether OSC feedback is arriving. For a remote destination, **Remote VRChat active** indicates recent feedback from the target. The relay cannot check another device's running processes. Click the OSC readout to edit the connection.

The relay checks the current avatar through the local VRChat OSCQuery service when available and listens for [avatar changes](https://docs.vrchat.com/docs/osc-avatar-parameters). A request alone doesn't confirm a switch. On a second device, enable the OSC return path to confirm the avatar. A stale status means the relay has no recent confirmation. Chat row feedback only confirms the local OSC path, not what other players see.

The relay saves the public ChatAvi theme and controls separately for each OSC destination. Other uploads can appear as compatible when they send ChatAvi controls. **Resync** resends the controls, chat layout, recent rows and visible artwork. It never requests an avatar switch or places the panel.

**Avatar → Chat theme** offers the same six choices as the public slider, in the same order. Each theme has a fixed palette. Older profiles with a retired theme open on Classic.

| Classic | Pixel | Floating chat |
| :---: | :---: | :---: |
| ![Classic chat with badges and emotes](docs/images/classic.png) | ![Pixel chat with a three-choice poll](docs/images/pixel-poll.png) | ![Floating chat with a checkerboard showing transparency](docs/images/floating-chat.png) |

| Channel tabs | Nameplates | IRC log |
| :---: | :---: | :---: |
| ![Chat grouped by Twitch channel](docs/images/channel-tabs.png) | ![Nameplates with colored sender labels](docs/images/nameplates.png) | ![Monospaced IRC chat with timestamps](docs/images/irc-log.png) |

**Place the panel.** Choose your head, root or either hand under **Attach to** and set the size from 25% to 200%. The relay sends changes on the Avatar page automatically. To leave it in the world, position it with your hand and toggle **Drop chat in world** in VRChat’s Expressions menu. Toggle it again to pick it up. **Hide chat panel locally** hides it from your own view while others can still see it.

**Share the controls.** Enable **Public theme slider** to let other players change the theme. Drag the handle to a label and release it to apply the theme for everyone.

**Project chat.** Enable **Project chat** and set a radius up to 50 m. Start small. **Lite** uses world depth and can draw on players. **Accurate** uses cameras to exclude players and costs more to render.

### Attach to another player

Use the updated **ChatAvi** PC upload or **ChatAvi Follow**. Older standard uploads lack the receivers. The relay checks for the local `ChatAvi_Picker` control through OSCQuery when available. With a remote or send-only connection, you can still use the controls manually.

1. Stand within about 3 m of a player who allows avatar interactions. Pick up any dropped panel first.
2. Open **Avatar → Attach to player**, choose **Head**, **Left hand** or **Right hand**, and enable **Show nearby numbers only to me**.
3. Look for a purple number above the other player’s selected body part in the world. Enter that number and click **Attach**. The labels disappear. The relay shows the requested target. Only the avatar shader can see whether the contact is in range. Click **Release** to return to your own mount.

After attaching, you can step back about **9 m horizontally** at default scale with the extended-range Follow avatar. The number picker stays nearby. The original Follow upload needs an avatar update for the extra range. The panel faces each viewer. The theme slider and projection stay on your own mount.

VRChat supplies up to [eight nearby contacts](https://creators.vrchat.com/common-components/contacts/#material-contacts) per receiver. Each outer zone has one receiver for heads and one for both hands. Crowding, visibility and interaction settings can limit tracking for individual viewers. If a viewer loses the target, they see chat at your ordinary mount until the selected contact returns. Keep that mount close to you so the renderer stays in view.

The relay repeats the target in layout updates, including an idle refresh every 20 seconds for late arrivals. Numbers belong to one instance and are never saved in a profile. The selection clears on detected world or avatar changes. If you send OSC to another device without a return path, **Release** before changing worlds.

### Changing worlds

Leave the relay running. When it detects a world entry or avatar reload, it restores panel and public display controls and refreshes chat, live polls, Hype Trains and visible artwork. Slow loads get extra attempts for up to 45 seconds. Place a dropped panel again in the new world. With **Remove when players leave** enabled, the relay clears auto-joined channels’ messages during local world changes and waits for VRCX to confirm the new lobby. Manually added channels stay connected.

For local VRChat the relay checks the latest VRChat log for the OSCQuery service port and new world entry markers. It keeps no log text or room IDs. On a remote device with the return port off, it cannot detect the exact transition. It repeats selected controls every 15 seconds and chat uses its normal replay cycle.

When VRChat returns `ChatAvi_Row`, the relay can slow down slightly if it misses repeated echoes and retry individual rows when chat is idle. The queue status shows how long the oldest waiting message has spent in the relay. Streamed emotes may stay unloaded during continuous fast chat.

### Emotes and bandwidth

The relay includes global artwork and channel artwork for `puck`, `shrimpyshrimp0` and `taletrap`. Built-in animated emotes keep their animation. **Avatar → Streamed emotes** controls how the relay sends and caches additional images.

Fansly supports inline icons, verified checkmarks and GIF stickers in both viewing modes. A GIF first appears as **[GIF]**. The first frame replaces the label once transferred. With spare slots and idle bandwidth, the relay cycles through up to three sampled frames using the existing avatar protocol. Standard leaves more room for animation. If the browser cannot read an image or streaming is off, the label remains.

| Streamed emotes | What changes |
| --- | --- |
| Off | Keeps built-in emotes and channel icons. Unknown emotes appear as text. |
| Standard | Uses one of eight shared image slots per emote. This is the default. |
| High quality | Sends 64 × 64 images with more colors. Each uses four slots and takes longer to arrive. |

Chat rows take priority over custom emotes. In a fast chat, an image may arrive after the text. **Chat rows per second** counts wrapped lines, so one long message can take several updates.

## Filters and local data

Under **Settings → Chat filters**, enter blocked usernames separated by commas. Enter banned words or phrases on separate lines or separate them with commas. Matching ignores capitalization and hides the entire incoming message. The [filter](Core/Protocol/ChatBotFilter.cs) also includes a permanent username and mention block.

The relay stores preferences in `%LOCALAPPDATA%\ChatAvi\relay.json`. The same directory holds encrypted Twitch credentials, browser profiles and cached artwork. Keep it private. To clear the relay’s Twitch credentials, disconnect and choose **Twitch → Account → Forget sign-in**.

<details>
<summary><strong>Optional VRCX integration</strong></summary>

1. Enable the platforms you want in **Modules**. Discovery supports Twitch, YouTube, Kick, TikTok and Fansly.
2. Open **VRCX** and select **Install VRCX bridge** or **Update VRCX bridge**. Fully quit and reopen VRCX.
3. Turn on **Discover lobby streamers**. With automatic connection enabled and a saved Twitch login, discovery starts even with an empty channel list. For manual startup, select **Connect** on any enabled platform tab. Disable Twitch in Modules to run without a Twitch login.

You can change discovery settings while connected. Turning off discovery removes temporary rooms and keeps your manual rooms. Changing the Twitch viewer-page or subscription options reconnects only the Twitch chat listener.

The bridge reads profile links and optionally links in notes and memos. For example, use `youtube.com/@creator`, `kick.com/creator`, `tiktok.com/@creator` or `fansly.com/creator`. Surrounding note text stays in VRCX. When enabled, public profile page lookups such as Linktree run only if there is no direct channel for an enabled module.

Twitch uses your connected account. Other platforms use public stream pages in a separate guest browser profile. These checks contact the platforms from your PC, two at a time. Consent prompts, restricted content and changes to a site's player can prevent detection. Review **Unconfirmed** links under **From VRCX** on the platform tab before adding them manually. Manual rooms can use your normal viewer sign-in.

The auto-join limit is shared across platforms. Only confirmed live channels in the current lobby can auto-join. Automatic rooms are temporary and manual rooms survive disconnects.

Enable **Show [LIVE] and platform icons in the Friends sidebar** to see where friends are streaming, even outside your lobby. Each live platform appears once beside the friend's name. Icons are bundled with the bridge. If you have an older bridge, click **Update VRCX bridge** and restart VRCX.

The installer backs up an existing `%APPDATA%\VRCX\custom.js` and adds a marked block. Choose **Remove VRCX bridge** and restart VRCX to remove the integration.

</details>

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| The preview works but the avatar is blank | Verify the avatar supports ChatAvi, enable OSC and check **Settings → OSC connection**. The default destination is `127.0.0.1:9000`. Click **Apply** after changing it. |
| You can see chat but a friend can’t | Ask them to choose **Show Avatar** in VRChat. The panel needs custom shaders and animations. |
| Classic still has a light background in VRChat | Change the radius under **Avatar → Public display** and then restore it to clear the palette saved by an older avatar. |
| The public slider moves but the relay doesn’t respond | For local VRChat, enable **Detect VRChat’s return port**. For another device, use the displayed launch option. The usual receive port is `9001`. For an OSC router, enter its forwarded port manually. Use a different port from the send port. |
| Other players see missing lines | Return **Chat rows per second** to the default of `4`, then lower it if gaps persist. |
| A poll or train is missing | Check the first Twitch channel and open **Show Twitch pages**. Confirm the event is visible there and dismiss any consent prompt. |
| A browser-based channel is empty | Open **View**, verify that the stream is live and chat is visible, then reload the viewer. |

## Build from source

Use Windows with the **.NET 11 SDK** and **Windows SDK**. The VRCX tests also use **Node.js**. The repository includes the protocol and preview artwork, so you can build without Unity.

Open **[ChatRelay.slnx](ChatRelay.slnx)** in Rider to see the WinUI app, Core and Tests together. Select **ChatRelay (Unpackaged)** to run or debug.

```powershell
dotnet build ChatRelay.slnx -c Debug
dotnet test Tests/RelayTests.csproj -c Release
dotnet run --project ChatRelay.csproj --launch-profile "ChatRelay (Unpackaged)"
```

To create `Builds/publish/ChatAvi Relay.exe`, run

```powershell
dotnet publish ChatRelay.csproj -c Release -p:PublishSingleFile=true -o Builds/publish
```

### Code map

| Area | Start here |
| --- | --- |
| OSC | [Packet encoding](Core/Osc/Transport/OscPacket.cs) · [UDP sender](Core/Osc/Transport/OscSender.cs) · [Avatar commands](Core/Osc/ChatPackets.cs) · [Incoming controls](Core/Osc/ThemeSliderInput.cs) |
| Chat delivery | [Queue and layout](Core/Feed) · [Scheduler](Window/RelayWindow.Scheduler.cs) · [Port controls](Window/RelayWindow.Osc.cs) |
| Storage | [Preferences](Core/Settings/RelaySettings.cs) · [Save and load](Core/Storage/RelaySettingsStore.cs) · [File locations](Core/Storage/RelayPaths.cs) |
| Platforms | [Add a chat source](Core/Sources/README.md) · [Browser hosts](Web) · [VRCX](Core/Vrcx) |
| Rendering | [Protocol](Core/Protocol) · [Artwork](Core/Artwork) · [Resources](Core/Resources) · [Preview](Preview) |
| Desktop app | [WinUI layout](RelayWindow.xaml) · [Window behavior](Window) · [Tests](Tests) |

### Releases and updates

The [GitHub Actions workflow](.github/workflows/relay.yml) tests and packages each branch push. On the default branch, it also publishes the current commit as a release.

GitHub builds check their originating repository for updates. The relay verifies the asset size, SHA-256 digest and executable version before installing an update for the next launch. Local builds skip update checks.

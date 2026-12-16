using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private int _selectionStart, _selectionLength;
    private PickerEmote[] _pickerEmotes = [];
    private string _offlineArtwork = "";
    private bool _demo, _manualOutput;

    private sealed record EffectChoice(string Name, ChatEffect Effect)
    {
        public override string ToString() => Name;
    }

    private void BindOfflineTools()
    {
        _test.Click += (_, _) =>
        {
            ResetFeed();
            _demo = !_demo;
            _test.Content = _demo ? "Stop sample chat" : "Play sample chat";
            if (_demo)
            {
                var room = SelectedRoom;
                var samples = TestMessages(room);
                for (int i = 0; i < samples.Length; i++)
                {
                    string other = room == "puck" ? "shrimpyshrimp0" : "puck";
                    samples[i].SetSampleOrigin(i < 3 || i >= 6 ? room : other, ChatArtwork.Current);
                    if (!_bots.Ignores(samples[i].Name) && !_bots.BlocksMessage(samples[i].Body))
                        Enqueue(samples[i]);
                }
            }
            _status.Text = _demo ? "Sending sample chat. Check the avatar in a VRChat mirror." : "Ready";
        };
        _message.TextChanged += (_, _) => _sendMessage.IsEnabled = !string.IsNullOrWhiteSpace(_message.Text);
        var sendKey = new KeyboardAccelerator { Modifiers = VirtualKeyModifiers.Control, Key = VirtualKey.Enter };
        sendKey.Invoked += (_, e) =>
        {
            e.Handled = true;
            if (TestTabs.SelectedItem == AlertTab) SendTestAlert();
            else SendOffline(false);
        };
        _message.KeyboardAccelerators.Add(sendKey);
        _sendMessage.Click += (_, _) => SendOffline(false);
        _example.Click += (_, _) => SendOffline(true);
        _channel.DropDownClosed += (_, _) => { if (_trainSchedule.Current != null) Preview(); };
        Picker.Opening += (_, _) => OpenPicker();
        Picker.Opened += (_, _) => EmoteSearch.Focus(FocusState.Programmatic);
        EmoteSearch.TextChanged += (_, _) => FilterEmotes();
        EmoteScope.SelectionChanged += (_, _) => FilterEmotes();
        EmoteGrid.ItemClick += (_, e) => ChooseEmote((PickerEmote)e.ClickedItem);
    }

    private void ShowTestTools()
    {
        bool alert = TestTabs.SelectedItem == AlertTab;
        bool poll = TestTabs.SelectedItem == PollTab;
        bool train = TestTabs.SelectedItem == TrainTab;
        TestColumns.Visibility = VisibleIf(!poll);
        Composer.Visibility = MessageComposer.Visibility = VisibleIf(!train);
        SenderHeading.Text = train ? "Passenger emotes" : "Sender";
        MessageActions.Visibility = _effect.Visibility = VisibleIf(!alert);
        AlertFields.Visibility = AlertActions.Visibility = SupportKind.Visibility = VisibleIf(alert);
        MessageLabel.Text = alert ? "Message (optional)" : "Message";
        PollTools.Visibility = VisibleIf(poll);
        TrainTools.Visibility = TrainArtworkHint.Visibility = VisibleIf(train);
        TestHint.Text = _session != null && (poll || train)
            ? "Disconnect from Twitch to test polls and Hype Trains."
            : "Sends to the preview and VRChat only.";
        if (OfflinePane.Visibility == Visibility.Visible) EditorScroll.ChangeView(null, 0, null, true);
    }

    internal static ChatMessage[] TestMessages(string? room = null)
    {
        var art = ChatArtwork.Current;
        room ??= art.Channels[0];
        var samples = art.SampleEmoteNames(room);
        string Sample(int index) => art.Text(room, samples[index % samples.Length], true);
        return [
        new("NovaFern","did you see that?","#AC66FF",""),
        new("RiverPixel","hey chat! "+Sample(0),"#FF5588",art.Badge(room,"moderator","1")+art.Badge(room,"subscriber","0")),
        new("MapleTV","oh there it is "+art.Emote("25","Kappa"),"#00C9AD",art.Badge(room,"premium","1")),
        ChatMessage.Sample("BlueHour","the lighting looks so good","#55AAFF","",ChatEffect.RainbowEclipse,art),
        new("OrbitCat","I was looking at the fish the whole time "+Sample(1),"#FF9944",art.Badge(room,"subscriber","3000")),
        new("Moss",art.Text(room,"same here NODDERS"),"#44DB83",art.Badge(room,"bits","1000")),
        ChatMessage.Sample("NovaFern","one more round?","#AC66FF","",ChatEffect.Gigantify,art),
        ChatMessage.Sample("Juniper","I'm in! "+Sample(2),"#F76E9C",art.Badge(room,"vip","1"),ChatEffect.EmoteParty,art)
        ];
    }

    private string OfflineSender => ChatArtwork.Literal(string.IsNullOrWhiteSpace(_sender.Text) ? "You" : _sender.Text.Trim());
    private string SelectedRoom => TwitchChat.NormalizeChannel(_channel.Text);

    private void OpenPicker()
    {
        _selectionStart = _message.SelectionStart;
        _selectionLength = _message.SelectionLength;
        _pickerEmotes = ChatArtwork.Current.PickerEmotes(SelectedRoom)
            .Select(icon => new PickerEmote(icon, _preview.IconAtlas)).ToArray();
        EmoteSearch.Text = "";
        EmoteScope.Items.Clear();
        if (SelectedRoom != "global" && _pickerEmotes.Any(item => item.Icon.Scope == SelectedRoom))
            EmoteScope.Items.Add("#" + SelectedRoom);
        EmoteScope.Items.Add("Global emotes");
        EmoteScope.SelectedIndex = 0;
        InsertMode.IsChecked = true;
        FilterEmotes();
    }

    private void FilterEmotes()
    {
        string scope = EmoteScope.SelectedItem is string name && name.StartsWith('#') ? name[1..] : "global";
        var matches = _pickerEmotes.Where(item => item.Icon.Scope == scope &&
            item.Name.Contains(EmoteSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        EmoteGrid.ItemsSource = matches;
        if (matches.Length > 0 && EmoteGrid.IsLoaded) EmoteGrid.ScrollIntoView(matches[0]);
        NoEmotes.Visibility = VisibleIf(matches.Length == 0);
    }

    private void ChooseEmote(PickerEmote item)
    {
        Picker.Hide();
        if (GiantMode.IsChecked == true)
        {
            if (BlockedOffline(item.Name)) return;
            QueueOffline(new ChatMessage(OfflineSender, "", "", "", effect: ChatEffect.Gigantify, effectSlot: item.Icon.Slot));
            return;
        }
        string draft = _message.Text;
        int start = Math.Min(_selectionStart, draft.Length);
        int end = Math.Min(start + _selectionLength, draft.Length);
        string before = start > 0 && !char.IsWhiteSpace(draft[start - 1]) ? " " : "";
        string after = end == draft.Length || !char.IsWhiteSpace(draft[end]) ? " " : "";
        string inserted = before + item.Name + after;
        _message.Text = draft[..start] + inserted + draft[end..];
        _message.Focus(FocusState.Programmatic);
        _message.Select(start + inserted.Length + (end < draft.Length && draft[end] == ' ' ? 1 : 0), 0);
    }

    private void SendOffline(bool example)
    {
        if (!example && string.IsNullOrWhiteSpace(_message.Text)) return;
        var art = ChatArtwork.Current;
        var room = SelectedRoom;
        var effect = _effect.SelectedItem is EffectChoice choice ? choice.Effect : ChatEffect.None;
        string text = _message.Text;
        if (example)
            text = effect == ChatEffect.Gigantify ? "Check out VoHiYo" : "Hello chat! " + art.SampleEmoteNames(room)[0];
        if (BlockedOffline(text)) return;
        string sender = OfflineSender;
        string? OfflineWord(string scope, string word) => word.StartsWith("twitch:", StringComparison.Ordinal) && word.Length > 7
            ? art.Emote(word.Substring(7), word, _stream.Twitch) : null;
        ChatMessage Format() => ChatMessage.Sample(sender, art.Text(room, text, true, OfflineWord), "", "", effect, art);
        var post = Format();
        if (text.Contains("twitch:", StringComparison.Ordinal)) _live.Add(post, Format);
        if (QueueOffline(post) && !example) _message.Text = "";
    }

    private bool BlockedOffline(string text, string? recipient = null)
    {
        if (!_bots.Ignores(OfflineSender) && !_bots.BlocksMessage(text) && !_bots.BlocksMessage(recipient))
            return false;
        ShowQueueStatus("Blocked by the chat filter. Review Settings to change your list.");
        return true;
    }

    private bool QueueOffline(ChatMessage post)
    {
        if (_waiting.IsFull)
        {
            ShowQueueStatus("Queue full. Try again when a message has been sent.");
            return false;
        }
        if (_session == null && !_readingPages) _status.Text = "Offline OSC active.";
        if (!_manualOutput && !_demo && _session == null && !_readingPages && !_repeatClear) ResetFeed();
        _manualOutput = true;
        if (TwitchChat.ValidChannel(SelectedRoom)) post.SetSampleOrigin(SelectedRoom, ChatArtwork.Current);
        Enqueue(post);
        Preview();
        return true;
    }
}

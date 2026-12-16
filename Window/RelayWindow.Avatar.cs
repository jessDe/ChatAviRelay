using ChatAvi.Osc;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private AvatarKind _avatar, _requested;
    private long _lastAvatarSeen, _lastReturn, _switchUntil, _nextQuery, _lastQueryAnswer, _avatarRevision;
    private bool _querying, _loadingProfile;
    private Dictionary<string, AvatarProfile> _avatarProfiles = new();
    private RowFeedback _feedback = new();
    private readonly SolidColorBrush _avatarIndicator = new();
    private readonly SolidColorBrush _clientIndicator = new();
    private static readonly Color Online = Color.FromArgb(255, 66, 197, 138);
    private static readonly Color Pending = Color.FromArgb(255, 235, 181, 73);
    private static readonly Color Inactive = Color.FromArgb(255, 148, 148, 153);

    private string ProfileKey(AvatarKind kind) => $"{_osc.Address}:{_osc.Port}/{kind}";

    private void BindAvatarStatus()
    {
        BindPlayerAttachment();
        AvatarDot.Fill = _avatarIndicator;
        ClientDot.Fill = _clientIndicator;
        WearAvatar.Click += (_, _) =>
        {
            if (!TrySend(OscPacket.SwitchToChatAvi(), "Avatar switch failed.", AvatarFeedback)) return;
            _requested = AvatarKind.Main;
            _switchUntil = Environment.TickCount64 + 20_000;
            _nextQuery = 0;
            ShowAvatarStatus();
        };
        ResyncAvatar.Click += (_, _) =>
        {
            if (!ChatAvatars.Known(_avatar) && _recovery.Settings.Count == 0)
                LoadAvatarProfile(AvatarKind.Main);
            _recovery.Entered(Environment.TickCount64);
            _nextQuery = 0;
            _status.Text = "Resending avatar controls and chat.";
            ShowAvatarStatus();
        };
        ShowAvatarStatus();
    }

    private void CaptureAvatarProfile()
    {
        if (_loadingProfile || !ChatAvatars.Known(_avatar)) return;
        _avatarProfiles[ProfileKey(_avatar)] = new(_preview.Theme, new(_recovery.Settings));
    }

    private void LoadAvatarProfile(AvatarKind kind)
    {
        if (!_avatarProfiles.TryGetValue(ProfileKey(kind), out var profile) || profile == null) return;
        _loadingProfile = true;
        try
        {
            _recovery.Load(profile);
            ThemePicker.SelectedIndex = PublicThemes.IndexOf(profile.Theme);
        }
        finally { _loadingProfile = false; }
    }

    private void RememberControl(SliderSignal signal, int value)
    {
        _recovery.Edited(signal, value, Environment.TickCount64);
        if (!ChatAvatars.Known(_avatar)) return;
        CaptureAvatarProfile();
        SaveSettings();
    }

    private void AvatarSeen(AvatarKind kind, bool reload)
    {
        if (kind == AvatarKind.Unknown) return;
        long now = Environment.TickCount64;
        // A private upload reports an unknown blueprint even while it echoes ChatAvi controls.
        if (!reload && kind == AvatarKind.Other && _avatar == AvatarKind.Compatible &&
            _lastReturn > 0 && now - _lastReturn < 20_000) return;
        if (reload || (kind != _avatar && _avatar != AvatarKind.Unknown && ChatAvatars.Known(kind)))
            ForgetPlayer();
        _lastAvatarSeen = now;
        if (kind == _requested) _requested = AvatarKind.Unknown;
        if (kind == _avatar && !reload) return;
        _avatarRevision++;
        _hasPicker = null;
        _slider.CancelDrag();
        bool different = _recovery.AvatarChanged((int)kind, now);
        if (different)
        {
            _feedback = new();
            ResetControlView();
        }
        var previous = _avatar;
        _avatar = kind;
        if (previous != kind && ChatAvatars.Known(kind))
        {
            // Edits made before the first identity response take precedence.
            var changes = _recovery.Settings.ToArray();
            LoadAvatarProfile(kind);
            foreach (var (signal, value) in changes) _recovery.Remember(signal, value);
            if (changes.Length > 0)
            {
                CaptureAvatarProfile();
                SaveSettings();
            }
        }
        if (kind == AvatarKind.Other) _lastReturn = 0;
        ShowAvatarStatus();
    }

    private async void QueryLocalAvatar()
    {
        long now = Environment.TickCount64;
        if (_querying || !_osc.IsLocal || _world.QueryPort == 0 || now < _nextQuery) return;
        var monitor = _world;
        long revision = _avatarRevision;
        _nextQuery = now + (now < _switchUntil && _requested != AvatarKind.Unknown ? 2_000 : 6_000);
        _querying = true;
        AvatarQueryResult result;
        try { result = await VrChatAvatarQuery.Read(monitor.QueryPort, _osc.Port); }
        finally { _querying = false; }
        if (_closing || monitor != _world || revision != _avatarRevision || result.Kind == AvatarKind.Unknown) return;
        _lastQueryAnswer = Environment.TickCount64;
        AvatarSeen(result.Kind, reload: false);
        _hasPicker = result.HasPicker;
        ShowAvatarStatus();
    }

    private void ShowAvatarStatus()
    {
        long now = Environment.TickCount64;
        bool fresh = _lastAvatarSeen > 0 && now - _lastAvatarSeen < 20_000;
        bool recentReturn = _lastReturn > 0 && now - _lastReturn < 12_000;
        bool recentQuery = _lastQueryAnswer > 0 && now - _lastQueryAnswer < 12_000;
        bool stopped = _osc.IsLocal && _client == ClientStatus.Stopped;
        bool wearing = fresh && (ChatAvatars.Known(_avatar) || _avatar == AvatarKind.Compatible);
        bool switching = _requested != AvatarKind.Unknown && now < _switchUntil;
        bool loading = _recovery.IsLoading && !stopped;
        ShowFollowSupport(recentQuery && !loading && !stopped && !switching ? _hasPicker : null);

        // A remote process can't be inspected. Report only recent OSC evidence.
        if (_osc.IsLocal)
        {
            ClientState.Text = _client switch
            {
                ClientStatus.Running => "VRChat running",
                ClientStatus.Stopped => "VRChat not running",
                ClientStatus.Unavailable => "VRChat status unknown",
                _ => "Checking VRChat…"
            };
            _clientIndicator.Color = _client == ClientStatus.Running ? Online : Inactive;
        }
        else
        {
            ClientState.Text = recentReturn || fresh ? "Remote VRChat active" : "Remote VRChat";
            _clientIndicator.Color = recentReturn || fresh ? Online : Inactive;
        }

        string name = _avatar == AvatarKind.Main ? "ChatAvi" : "compatible avatar";
        AvatarState.Text = loading ? "Loading world…" :
            switching ? "Switching to ChatAvi…" :
            wearing ? $"Wearing {name}" : fresh && _avatar == AvatarKind.Other ? "Wearing another avatar" :
            stopped ? "No active avatar" : _lastAvatarSeen > 0 ? "Avatar status stale" : "Avatar unconfirmed";
        _avatarIndicator.Color = switching || loading ? Pending : wearing ? Online : Inactive;

        bool canSend = !stopped || fresh || recentReturn;
        WearAvatar.IsEnabled = canSend && !switching && !(fresh && _avatar == AvatarKind.Main);
        ResyncAvatar.IsEnabled = canSend && !loading && !_recovery.WaitingForReplay && !switching &&
            !(fresh && _avatar == AvatarKind.Other);
        AvatarFeedback.Text = !switching && _requested != AvatarKind.Unknown
            ? "Switch unconfirmed. Check OSC and your VRChat favorites or recents."
            : _sliderInput == null ? "Send only · Return unavailable"
            : _feedback.Recent(now) ? "Receiving chat row feedback"
            : recentReturn ? "Receiving avatar controls"
            : recentQuery ? "OSCQuery active · No OSC return"
            : stopped ? $"Listening on UDP {_sliderPort}"
            : $"No recent feedback on UDP {_sliderPort}";
    }
}

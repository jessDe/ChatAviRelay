using Microsoft.UI.Dispatching;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private AvatarRecovery _recovery = new();
    private VrChatWorldMonitor _world = new(VrChatOscPort.LogDirectory);
    private DispatcherQueueTimer _recoveryTimer = null!;
    private bool _readingWorld, _reflectPanel;
    private ClientStatus _client;

    private void StartRecovery()
    {
        _recoveryTimer = DispatcherQueue.CreateTimer();
        _recoveryTimer.Interval = TimeSpan.FromSeconds(1);
        _recoveryTimer.Tick += (_, _) => CheckRecovery();
        _recoveryTimer.Start();
        CheckRecovery();
    }

    private void ResetControlSession()
    {
        _recovery = new();
        _world = new(VrChatOscPort.LogDirectory);
        _feedback = new();
        _client = ClientStatus.Checking;
        _avatar = _requested = AvatarKind.Unknown;
        _lastAvatarSeen = _lastReturn = _lastQueryAnswer = _switchUntil = _nextQuery = 0;
        _avatarRevision++;
        ResetControlView();
        ShowAvatarStatus();
    }

    private void ResetControlView()
    {
        ReflectControl(SliderSignal.AvatarChanged, 0);
        ReflectPanel(SliderSignal.Mount, 0);
        ReflectPanel(SliderSignal.Size, 4);
        ReflectPanel(SliderSignal.HideLocal, 0);
        PanelStatus.Text = "";
    }

    private void ReflectPanel(SliderSignal signal, int value)
    {
        _reflectPanel = true;
        try
        {
            switch (signal)
            {
                case SliderSignal.Mount: PanelMount.SelectedIndex = value; break;
                case SliderSignal.Size: PanelSize.SelectedIndex = value - 1; break;
                case SliderSignal.HideLocal: HidePanel.IsChecked = value == 1; break;
            }
        }
        finally { _reflectPanel = false; }
    }

    private async void CheckRecovery()
    {
        if (_closing || _readingWorld) return;
        if (_osc.IsLocal)
        {
            var monitor = _world;
            _readingWorld = true;
            WorldEvent change;
            ClientStatus client;
            try { (change, client) = await Task.Run(() => (monitor.Poll(), VrChatClient.CheckLocal())); }
            finally { _readingWorld = false; }
            if (_closing || monitor != _world) return;
            bool exited = client == ClientStatus.Stopped && _client == ClientStatus.Running;
            _client = client;
            if (exited || change != WorldEvent.None)
            {
                // Discard the previous client's replies, including an in-flight OSCQuery.
                ForgetPlayer();
                _slider.CancelDrag();
                _avatarRevision++;
                _lastReturn = _lastAvatarSeen = _nextQuery = _lastQueryAnswer = 0;
                _feedback = new();
                if (exited) _avatar = _requested = AvatarKind.Unknown;
            }
            if (change != WorldEvent.None)
            {
                ChangeLobby(change == WorldEvent.Loading);
                if (change == WorldEvent.Loading) _recovery.Loading(Environment.TickCount64);
                else _recovery.Entered(Environment.TickCount64);
            }
            if (!_recovery.IsLoading && client != ClientStatus.Stopped) QueryLocalAvatar();
        }

        long now = Environment.TickCount64;
        if (_lobby?.Loading == true && now >= _lobbyResumeAt) ChangeLobby(false);
        var oldMode = _recovery.Settings.GetValueOrDefault(SliderSignal.Accurate);
        var step = _recovery.TakeStep(now, _sliderInput == null, _lastReturn != 0 && now - _lastReturn < 6_000);
        if (oldMode != _recovery.Settings.GetValueOrDefault(SliderSignal.Accurate))
        {
            CaptureAvatarProfile();
            SaveSettings();
        }
        ShowAvatarStatus();
        if (step == RecoveryStep.None) return;
        if (_avatar == AvatarKind.Other && now - _lastAvatarSeen < 20_000) return;
        var settings = _recovery.Settings;
        if (settings.Count > 0)
        {
            foreach (var (signal, value) in settings) ReflectControl(signal, value, fromAvatar: false);
            if (TrySend(ChatPackets.Restore(settings), "Could not restore avatar controls.", DisplaySyncStatus)
                && step == RecoveryStep.Replay)
                DisplaySyncStatus.Text = $"Restored settings sent to {_osc.Destination} at {DateTime.Now:T}.";
        }
        if (step == RecoveryStep.Replay && ShowPlayerNumbers.IsChecked == true) SendPicker();
        if (step == RecoveryStep.Replay && (HasFeed || _trainSchedule.Current != null || settings.Count > 0 || NeedsLayoutRefresh || ChatAvatars.Known(_avatar)))
            ReplayAvatar();
    }

    // Use the ordinary paced sender. Rebuilding the feed would re-trigger
    // alerts, discard moderation changes and interrupt connected channels.
    private void ReplayAvatar()
    {
        _themePending = true;
        if (_poll != null) _pollFeed.RepaintAll();
        if (HasFeed)
        {
            _pollFeed.RepaintChat(_history);
            _stream.ReplayVisible();
            RestartReplay();
        }
        _trainSchedule.PortChanged(Environment.TickCount64);
        ScheduleNext();
    }
}

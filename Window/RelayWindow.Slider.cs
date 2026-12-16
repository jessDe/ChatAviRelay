using System.Globalization;
using System.Net.Sockets;
using ChatAvi.Osc;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using VirtualKey = Windows.System.VirtualKey;

namespace ChatAvi;

public sealed partial class RelayWindow : Window
{
    private readonly ThemeSlider _slider = new();
    private ThemeSliderInput? _sliderInput;
    private int _sliderPort = ThemeSliderInput.DefaultPort;
    private bool _autoSliderPort = true;
    private bool DetectLocalPort => _osc.IsLocal && _autoSliderPort;
    private DispatcherQueueTimer _portCheck = null!;
    private int _portRequest;
    private string _lastControl = "";
    private string _portWarning = "";

    private void BindAvatarControls()
    {
        PanelMount.SelectionChanged += (_, _) =>
        {
            if (!_reflectPanel && PanelMount.SelectedIndex >= 0)
                SendPanel(SliderSignal.Mount, PanelMount.SelectedIndex);
        };
        PanelSize.SelectionChanged += (_, _) =>
        {
            if (!_reflectPanel && PanelSize.SelectedIndex >= 0)
                SendPanel(SliderSignal.Size, PanelSize.SelectedIndex + 1);
        };
        HidePanel.Click += (_, _) => SendPanel(SliderSignal.HideLocal, HidePanel.IsChecked == true ? 1 : 0);
        ShareThemeSlider.Click += (_, _) => SendDisplay(SliderSignal.Visible, ShareThemeSlider.IsChecked == true ? 1 : 0);
        ShareProjection.Click += (_, _) => SendDisplay(SliderSignal.Project, ShareProjection.IsChecked == true ? 1 : 0);

        // Unlike Click, these events also fire when OnSlider reflects VRChat's
        // values back into the controls. The incoming state is already in _slider.
        ProjectionMode.SelectionChanged += (_, _) =>
        {
            int mode = ProjectionMode.SelectedIndex;
            if (mode >= 0 && (mode == 1) != _slider.Accurate)
                SendDisplay(SliderSignal.Accurate, mode);
        };
        ShareRadius.ValueChanged += (_, e) =>
        {
            int radius = double.IsFinite(e.NewValue)
                ? (int)Math.Round(Math.Clamp(e.NewValue, 1, ThemeSlider.MaxRadius)) : _slider.Radius;
            if (radius != _slider.Radius) SendDisplay(SliderSignal.Radius, radius);
            if (e.NewValue != _slider.Radius) ShareRadius.Value = _slider.Radius;
        };
    }

    private void InitializeSliderInput()
    {
        SliderPort.Text = _sliderPort.ToString(CultureInfo.InvariantCulture);
        _portCheck = DispatcherQueue.CreateTimer();
        _portCheck.Interval = TimeSpan.FromSeconds(15);
        _portCheck.IsRepeating = true;
        _portCheck.Tick += (_, _) => DetectSliderPort();
        AutoSliderPort.Click += (_, _) =>
        {
            _autoSliderPort = AutoSliderPort.IsChecked == true;
            ConfigurePortMode();
            SaveSettings();
        };
        ApplySliderPort.Click += (_, _) => ApplyReceivePort();
        SliderPort.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            ApplyReceivePort();
        };
        ConfigurePortMode();
        if (!DetectLocalPort) BindSliderPort(_sliderPort);
        StartRecovery();
    }

    private void SwitchControlDevice()
    {
        // A previous device must no longer control this session, even if the
        // new adapter is offline or the receive port is occupied.
        _sliderInput?.Dispose();
        _sliderInput = null;
        _portWarning = "";
        ResetControlSession();
        ConfigurePortMode();
        if (!DetectLocalPort) BindSliderPort(_sliderPort);
    }

    private void ConfigurePortMode()
    {
        _portRequest++;
        AutoSliderPort.Visibility = VisibleIf(_osc.IsLocal);
        AutoSliderPort.IsChecked = DetectLocalPort;
        SliderPort.IsEnabled = !DetectLocalPort;
        ApplySliderPort.Content = DetectLocalPort ? "Detect" : "Apply";
        UpdateRemoteHelp();
        if (DetectLocalPort)
        {
            _portCheck.Start();
            DetectSliderPort();
        }
        else
        {
            _portCheck.Stop();
            _portWarning = "";
            ShowSliderStatus();
        }
    }

    // The relay can start before VRChat. Recheck the launch header off the UI thread.
    private async void DetectSliderPort()
    {
        if (!DetectLocalPort || _closing) return;
        int request = ++_portRequest, send = _osc.Port;
        var detected = await Task.Run(() => VrChatOscPort.Detect(VrChatOscPort.LogDirectory, send));
        if (_closing || request != _portRequest) return;
        int port = detected ?? ThemeSliderInput.DefaultPort;
        if (_sliderInput != null && _sliderPort == port && _portWarning.Length == 0) return;
        _portWarning = "";
        if (!BindSliderPort(port))
        {
            // A router may own the VRChat destination and forward to the usual port.
            if (_sliderInput == null && port != ThemeSliderInput.DefaultPort && send != ThemeSliderInput.DefaultPort)
                BindSliderPort(ThemeSliderInput.DefaultPort);
            _portWarning = $"Could not use UDP {port}. ";
            ShowSliderStatus();
        }
        SliderPort.Text = _sliderPort.ToString(CultureInfo.InvariantCulture);
    }

    private void SendPanel(SliderSignal signal, int value)
    {
        var panel = signal switch
        {
            SliderSignal.Mount => ChatPackets.Panel(mount: value),
            SliderSignal.Size => ChatPackets.Panel(size: value),
            SliderSignal.HideLocal => ChatPackets.Panel(hide: value == 1),
            _ => throw new ArgumentOutOfRangeException(nameof(signal))
        };
        if (!TrySend(panel, "Panel settings failed.", PanelStatus)) return;
        RememberControl(signal, value);
        PanelStatus.Text = $"Sent to {_osc.Destination} at {DateTime.Now:T}.";
    }

    private void SendDisplay(SliderSignal signal, int value)
    {
        var display = ChatPackets.Display(signal, value);
        if (!TrySend(display, "Could not send display settings.", DisplaySyncStatus)) return;
        RememberControl(signal, value);
        // Update the shared layout even when the return port is disabled.
        _slider.Receive(signal, value, _preview.Theme);
        if (_sliderInput != null) ShowSliderStatus();
        _themePending = true;
        ScheduleNext();
        DisplaySyncStatus.Text = $"Sent to {_osc.Destination} at {DateTime.Now:T}.";
    }

    private void ApplyReceivePort()
    {
        if (DetectLocalPort) { DetectSliderPort(); return; }
        if (!ushort.TryParse(SliderPort.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port == _osc.Port)
        {
            SliderStatus.Text = "Choose a receive port from 1 to 65535 different from OSC send, or enter 0 to turn off.";
            return;
        }
        if (BindSliderPort(port)) SaveSettings();
    }

    private bool BindSliderPort(int port)
    {
        if (port == _osc.Port)
        {
            SliderStatus.Text = "Choose a receive port different from the send port.";
            return false;
        }
        if (_sliderInput != null && port == _sliderPort) { ShowSliderStatus(); return true; }

        // Bind before retiring the previous port. A busy port must not interrupt chat.
        ThemeSliderInput? next = null;
        if (port != 0)
        {
            var queue = DispatcherQueue;
            try
            {
                next = new ThemeSliderInput(port,
                    (signal, value) => queue.TryEnqueue(() =>
                    {
                        if (!_closing && next == _sliderInput) OnSlider(signal, value);
                    }),
                    error => queue.TryEnqueue(() =>
                    {
                        if (_closing || next != _sliderInput) return;
                        _sliderInput?.Dispose();
                        _sliderInput = null;
                        UpdateRemoteHelp();
                        _slider.CancelDrag();
                        SliderStatus.Text = $"Avatar controls stopped on UDP {port}. {error.Message} Click Apply to retry.";
                    }), _osc.Address);
            }
            catch (SocketException ex)
            {
                string active = _sliderInput == null ? "Avatar control input is off." : $"Still listening on UDP {_sliderPort}.";
                SliderStatus.Text = $"Cannot listen on UDP {port} ({ex.SocketErrorCode}). {active} Choose another port or click Apply to retry.";
                return false;
            }
        }
        _sliderInput?.Dispose();
        _sliderInput = next;
        _sliderPort = port;
        SliderPort.Text = port.ToString(CultureInfo.InvariantCulture);
        UpdateRemoteHelp();
        _slider.CancelDrag();
        ShowSliderStatus();
        return true;
    }

    private void UpdateRemoteHelp()
    {
        RemoteOscHelp.Visibility = VisibleIf(!_osc.IsLocal);
        if (_osc.IsLocal) return;
        RemoteOscHelp.Text = _sliderInput == null
            ? "Enter the return port manually for this device. Use 0 for send only."
            : $"To receive controls from {_osc.Address}, set this launch option on the VRChat PC and restart VRChat:\n" +
              $"--osc={_osc.Port}:{_sliderInput.LocalAddress}:{_sliderPort}";
    }

    private void ShowSliderStatus() => SliderStatus.Text = _portWarning + (_sliderInput == null
        ? "Avatar control input is off."
        : $"Listening on UDP {_sliderPort}. " + (_lastControl.Length == 0
            ? "Waiting for an avatar control change."
            : _lastControl + $" · Slider {(_slider.Visible ? "on" : "off")} · Projection {(_slider.Project ? "on" : "off")} · {_slider.Radius} m"));

    private void OnSlider(SliderSignal signal, int value)
    {
        long now = Environment.TickCount64;
        if (signal == SliderSignal.AvatarChanged)
        {
            AvatarSeen((AvatarKind)value, reload: true);
            return;
        }
        if (_avatar == AvatarKind.Other && now - _lastAvatarSeen < 1000) return;
        bool resumed = _lastReturn > 0 && now - _lastReturn > 10_000;
        _lastReturn = _lastAvatarSeen = now;
        if (!ChatAvatars.Known(_avatar)) _avatar = AvatarKind.Compatible;
        if (signal == SliderSignal.ReceiverReset || (resumed && signal == SliderSignal.Row))
        {
            _slider.CancelDrag();
            _recovery.Entered(now);
        }
        if (signal == SliderSignal.ReceiverReset)
        {
            ForgetPlayer();
            return;
        }
        _recovery.Feedback(now);
        if (signal == SliderSignal.Row) { _feedback.Echo(value, now); return; }
        int oldMode = _recovery.Settings.GetValueOrDefault(SliderSignal.Accurate);
        if (_recovery.AcceptInput(signal, value, now)) ReflectControl(signal, value);
        if (oldMode != _recovery.Settings.GetValueOrDefault(SliderSignal.Accurate))
        {
            CaptureAvatarProfile();
            SaveSettings();
        }
    }

    private void ReflectControl(SliderSignal signal, int value, bool fromAvatar = true)
    {
        if (signal is SliderSignal.Mount or SliderSignal.Size or SliderSignal.HideLocal)
        {
            ReflectPanel(signal, value);
            return;
        }
        var before = (_slider.Visible, _slider.Project, _slider.Radius, _slider.Accurate);
        var theme = _slider.Receive(signal, value, _preview.Theme);
        if (theme.HasValue)
        {
            ThemePicker.SelectedIndex = PublicThemes.IndexOf(theme.Value);
            // Reassert even a same-stop release if the avatar missed the last layout.
            _themePending = true;
            long now = Environment.TickCount64;
            if (!_repeatClear && now - _lastSentAt >= 50 && now >= HoldUntil)
                SendLayout();
            else ScheduleNext();
        }
        if (fromAvatar) _lastControl = signal switch
        {
            SliderSignal.AvatarChanged => "",
            SliderSignal.Drag when theme.HasValue => $"Applied {ThemePicker.SelectedItem} at {DateTime.Now:T}",
            SliderSignal.Drag when value > 0 && _slider.Visible => "Moving slider",
            SliderSignal.Drag => _lastControl,
            _ => $"Received {DateTime.Now:T}"
        };
        if (_sliderInput != null) ShowSliderStatus();
        if (signal == SliderSignal.AvatarChanged)
        {
            ShareThemeSlider.IsChecked = ShareProjection.IsChecked = false;
            ProjectionMode.SelectedIndex = 0;
            ShareRadius.Value = _slider.Radius;
            DisplaySyncStatus.Text = "";
        }
        if (before == (_slider.Visible, _slider.Project, _slider.Radius, _slider.Accurate)) return;
        if (before.Accurate != _slider.Accurate) ProjectionMode.SelectedIndex = _slider.Accurate ? 1 : 0;
        if (before.Visible != _slider.Visible) ShareThemeSlider.IsChecked = _slider.Visible;
        if (before.Project != _slider.Project) ShareProjection.IsChecked = _slider.Project;
        if (before.Radius != _slider.Radius) ShareRadius.Value = _slider.Radius;
        DisplaySyncStatus.Text = "";
        if (signal == SliderSignal.Drag || (signal == SliderSignal.Radius && !_slider.Project)) return;
        _themePending = true;
        ScheduleNext();
    }
}

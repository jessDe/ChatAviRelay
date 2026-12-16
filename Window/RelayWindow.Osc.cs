using System.Globalization;
using System.Net.Sockets;
using ChatAvi.Osc;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VirtualKey = Windows.System.VirtualKey;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private readonly OscSender _osc = new();

    private void BindOutputPort()
    {
        ShowPort();
        ApplyButton.Click += (_, _) => ApplyPort();
        OscAddress.KeyDown += ApplyOnEnter;
        _port.KeyDown += ApplyOnEnter;

        void ApplyOnEnter(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            ApplyPort();
        }
    }

    private bool TrySend(OscPacket packet, string error = "OSC send failed.", TextBlock? status = null,
        bool reportFailure = true)
    {
        try
        {
            _osc.Send(packet);
            return true;
        }
        catch (SocketException ex)
        {
            if (reportFailure && !_closing) (status ?? _status).Text = $"{error} {ex.Message}";
            return false;
        }
    }

    private void SendRow(int slot, ChatMessage? alert = null, bool repair = false, byte[]? frameGlyphs = null)
    {
        if (TrySend(ChatPackets.Feed(_history, slot, _pollFeed, _preview.Theme, _slider, alert, _attachment, frameGlyphs)) && !repair)
            _feedback.Sent(slot, Environment.TickCount64);
        RecordTransmission(slot, Environment.TickCount64);
    }

    private void TrySendTrain(HypeTrainStatus? status) =>
        TrySend(ChatPackets.Train(status, _passengers.Seats), "OSC train update failed.");

    // Even on a socket error, respect the minimum spacing before the next attempt.
    private void RecordTransmission(int slot, long now)
    {
        _lastSlot = slot;
        _lastSentAt = now;
        ScheduleNext();
    }

    private void ShowPort()
    {
        OscAddress.Text = _osc.Address.ToString();
        _port.Text = _osc.Port.ToString(CultureInfo.InvariantCulture);
        UpdateOutputDescription();
    }

    private void UpdateOutputDescription() =>
        OutputDescription.Text = _osc.IsLocal
            ? $"OSC {_osc.Port}   ·   {_rowsPerSecond} rows/s"
            : $"OSC {_osc.Destination}   ·   {_rowsPerSecond} rows/s";

    private void ApplyPort()
    {
        if (OscSender.ParseAddress(OscAddress.Text) is not { } address)
        {
            _status.Text = $"Enter localhost or a device IPv4 address. Still sending to {_osc.Destination}.";
            OscAddress.Focus(FocusState.Programmatic);
            OscAddress.SelectAll();
            return;
        }
        if (!ushort.TryParse(_port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port == 0)
        {
            _status.Text = $"Enter a port from 1 to 65535. Active port is {_osc.Port}.";
            _port.Focus(FocusState.Programmatic);
            _port.SelectAll();
            return;
        }
        if (_sliderInput != null && port == _sliderPort)
        {
            _status.Text = "Choose different ports for OSC send and avatar controls.";
            return;
        }
        bool changedDevice = !_osc.Address.Equals(address);
        if (changedDevice || _osc.Port != port)
        {
            if (_poll != null)
                TrySend(ChatPackets.Feed(_history, 0), reportFailure: false);
            if (_trainSchedule.NeedsStop) TrySendTrain(null);
            ForgetPlayer(immediate: true);
            _osc.Address = address;
            _osc.Port = port;
            if (changedDevice) SwitchControlDevice();
            else
            {
                ResetControlSession();
                if (_osc.IsLocal) DetectSliderPort();
                else UpdateRemoteHelp();
            }
            _status.Text = $"OSC destination set to {_osc.Destination}.";
            _lastSlot = -1;
            _lastSentAt = Environment.TickCount64 - OscTiming.RemoteSampleMs;
            ReplayAvatar();
        }
        ShowPort();
        SaveSettings();
    }
}

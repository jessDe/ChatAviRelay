using System.Globalization;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private PlayerAttachment _attachment;
    private bool? _hasPicker;
    private FollowPoint SelectedPoint => (FollowPoint)(PlayerPoint.SelectedIndex + 1);

    private void BindPlayerAttachment()
    {
        ShowPlayerNumbers.Checked += (_, _) => SendPicker();
        ShowPlayerNumbers.Unchecked += (_, _) => SendPicker();
        PlayerPoint.SelectionChanged += (_, _) =>
        {
            if (ShowPlayerNumbers.IsChecked == true) SendPicker();
        };
        AttachPlayer.Click += (_, _) => AttachToPlayer();
        ReleasePlayer.Click += (_, _) => ReleaseAttachment();
    }

    private void ShowFollowSupport(bool? available)
    {
        // A remote OSC target may have no query service. Allow manual use there.
        PlayerPoint.IsEnabled = PlayerNumber.IsEnabled = available != false;
        ShowPlayerNumbers.IsEnabled = AttachPlayer.IsEnabled = available != false;
        FollowSupport.Text = available switch
        {
            true => "VRChat reports the player number control is available.",
            false => "This avatar has no player number control. Wear an updated ChatAvi or ChatAvi Follow on PC.",
            null => "Follow support unconfirmed. Requires an updated ChatAvi or ChatAvi Follow on PC."
        };
    }

    private void SendPicker()
    {
        var point = ShowPlayerNumbers.IsChecked == true ? SelectedPoint : FollowPoint.Off;
        if (TrySend(ChatPackets.Picker(point), "Could not update player numbers.", PlayerStatus))
            ShowTarget();
    }

    private void ShowTarget()
    {
        if (ShowPlayerNumbers.IsChecked == true)
        {
            string where = SelectedPoint switch
            {
                FollowPoint.LeftHand => "left hands",
                FollowPoint.RightHand => "right hands",
                _ => "heads"
            };
            PlayerStatus.Text = $"Look above other players’ {where} for a purple number within 3 m. Only you see it.";
            return;
        }

        if (!_attachment.Active)
        {
            PlayerStatus.Text = "Only the panel follows. The slider and projection stay on your own mount.";
            return;
        }

        var target = (Microsoft.UI.Xaml.Controls.ComboBoxItem)PlayerPoint.Items[(int)_attachment.Point - 1];
        PlayerStatus.Text = $"Requested #{_attachment.PlayerId} · {target.Content}. Check the panel in VRChat. The relay can’t confirm tracking or distance.";
    }

    private void AttachToPlayer()
    {
        if (!int.TryParse(PlayerNumber.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture,
                out var id) || id < 1)
        {
            PlayerStatus.Text = "Enter the positive number shown by the player in VRChat.";
            return;
        }

        _attachment = new(id, SelectedPoint);
        ShowTarget();
        ShowPlayerNumbers.IsChecked = false;
        QueueAttachment();
    }

    private void ReleaseAttachment()
    {
        _attachment = default;
        PlayerNumber.Text = "";
        ShowPlayerNumbers.IsChecked = false;
        PlayerStatus.Text = "Using your own chat mount.";
        // An explicit Release also clears a target left by a previous relay session.
        QueueAttachment();
    }

    private void ForgetPlayer(bool immediate = false)
    {
        if (!_attachment.Active && ShowPlayerNumbers.IsChecked != true && PlayerNumber.Text.Length == 0) return;
        ReleaseAttachment();
        if (immediate) SendLayout();
    }

    private void QueueAttachment()
    {
        // Use the existing paced layout + repeat so no chat row is overwritten.
        _themePending = true;
        ScheduleNext();
    }
}

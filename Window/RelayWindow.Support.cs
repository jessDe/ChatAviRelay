using Newtonsoft.Json.Linq;
using Microsoft.UI.Xaml.Controls;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private AlertSettings _alerts = new();

    private void ShowAlertHint()
    {
        SubAlertsHint.Text = "Enable subscription alerts to receive live subs and gifts.";
        SubAlertsHint.Visibility = VisibleIf(SubAlerts.IsChecked != true);
    }

    private void InitializeAlertSettings()
    {
        TestAlertSettings.Click += (_, _) =>
        {
            Nav.SelectedItem = _platformPages[ChatProviders.Twitch];
            TwitchAlerts.IsExpanded = true;
            EditorScroll.UpdateLayout();
            TwitchAlerts.StartBringIntoView();
        };
        ShowAlertHint();
        SubAlerts.Click += (_, _) =>
        {
            if (SubAlerts.IsChecked == true && _channels.Count > TwitchChat.MaxRoomsWithAlerts)
            {
                SubAlerts.IsChecked = false;
                _status.Text = $"Keep at most {TwitchChat.MaxRoomsWithAlerts} Twitch chats to enable subscription alerts.";
                return;
            }
            ShowAlertHint();
            ApplyTwitchOptions();
        };

        static AlertOutput Read(CheckBox message, CheckBox particles) =>
            (message.IsChecked == true ? AlertOutput.Message : AlertOutput.Off) |
            (particles.IsChecked == true ? AlertOutput.Particles : AlertOutput.Off);

        void SaveAlerts()
        {
            _alerts = new AlertSettings(Read(BitsMessage,BitsParticles), Read(SubMessage,SubParticles),
                Read(ResubMessage,ResubParticles), Read(GiftMessage,GiftParticles), Read(BundleMessage,BundleParticles));
            SaveSettings();
        }

        void SetRow(CheckBox message, CheckBox particles, AlertOutput value)
        {
            message.IsChecked = value.HasFlag(AlertOutput.Message);
            particles.IsChecked = value.HasFlag(AlertOutput.Particles);
            message.Checked += (_, _) => SaveAlerts();
            message.Unchecked += (_, _) => SaveAlerts();
            particles.Checked += (_, _) => SaveAlerts();
            particles.Unchecked += (_, _) => SaveAlerts();
        }
        SetRow(BitsMessage,BitsParticles,_alerts.Bits);
        SetRow(SubMessage,SubParticles,_alerts.Sub);
        SetRow(ResubMessage,ResubParticles,_alerts.Resub);
        SetRow(GiftMessage,GiftParticles,_alerts.Gift);
        SetRow(BundleMessage,BundleParticles,_alerts.Bundle);
    }

    private void InitializeSupport()
    {
        InitializeAlertSettings();
        SupportKind.SelectionChanged += (_, _) =>
        {
            int kind = SupportKind.SelectedIndex;
            SupportPrefix.Visibility = VisibleIf(kind == 0);
            SupportAmount.Visibility = VisibleIf(kind is 0 or 2 or 4);
            SupportAmount.Header = kind switch { 2 => "Months subscribed", 4 => "Gift count", _ => "Bits" };
            SupportAmount.Value = kind switch { 2 => 12, 4 => 10, _ => 100 };
            SupportPlan.Visibility = VisibleIf(kind != 0);
            if (kind >= 3 && SupportPlan.SelectedIndex == 3) SupportPlan.SelectedIndex = 0;
            PrimePlan.Visibility = VisibleIf(kind < 3);
            SupportRecipient.Visibility = VisibleIf(kind == 3);
            SupportAnonymous.Visibility = VisibleIf(kind >= 3);
        };
        TestSupport.Click += (_, _) => SendTestAlert();
    }

    private void SendTestAlert()
    {
        int kind = SupportKind.SelectedIndex;
        if (BlockedOffline(_message.Text, kind == 3 ? SupportRecipient.Text : null)) return;
        int amount = double.IsFinite(SupportAmount.Value) ? (int)Math.Clamp(Math.Round(SupportAmount.Value),1,1000000) : 1;
        SupportAmount.Value = amount;
        string room = SelectedRoom;
        var sample = new JObject
        {
            ["broadcaster_user_login"] = room, ["chatter_user_name"] = OfflineSender,
            ["message_id"] = Guid.NewGuid().ToString("N"), ["color"] = "#B393FF",
            ["chatter_is_anonymous"] = kind >= 3 && SupportAnonymous.IsChecked == true,
            ["message"] = new JObject { ["text"] = "" }
        };
        if (kind == 0)
        {
            string prefix = (SupportPrefix.SelectedItem as Microsoft.UI.Xaml.Controls.ComboBoxItem)?.Content?.ToString() ?? "Cheer";
            sample["cheer"] = new JObject { ["bits"] = amount };
            sample["message"] = JObject.FromObject(new
            {
                text = prefix + amount,
                fragments = new[] { new { type = "cheermote", cheermote = new { prefix, bits = amount } } }
            });
        }
        else
        {
            string type = kind switch { 2 => "resub", 3 => "sub_gift", 4 => "community_sub_gift", _ => "sub" };
            sample["notice_type"] = type;
            var detail = new JObject
            {
                ["sub_tier"] = SupportPlan.SelectedIndex switch { 1 => "2000", 2 => "3000", _ => "1000" },
                ["is_prime"] = kind < 3 && SupportPlan.SelectedIndex == 3
            };
            if (kind == 2) detail["cumulative_months"] = amount;
            if (kind == 3) detail["recipient_user_name"] = string.IsNullOrWhiteSpace(SupportRecipient.Text) ? "MapleTV" : SupportRecipient.Text.Trim();
            if (kind == 4) detail["total"] = amount;
            sample[type] = detail;
        }
        var art = ChatArtwork.Current;
        var alert = ChatMessage.FromEvent(sample,art,DateTimeOffset.UtcNow);
        if (_alerts.For(alert.Burst) == AlertOutput.Off)
        {
            ShowQueueStatus("This alert is hidden. Enable Message or Particles under Twitch → Bits and subscriptions.");
            return;
        }
        string body = TwitchSupport.WithMessage(alert.Body,art.Text(room,_message.Text,true));
        QueueOffline(new ChatMessage(alert.Name,body,alert.Color,"",effect:alert.Effect)
            { Burst = alert.Burst, BurstSlot = alert.BurstSlot });
    }
}

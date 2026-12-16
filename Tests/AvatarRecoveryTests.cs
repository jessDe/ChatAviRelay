using NUnit.Framework;
using static ChatAvi.OscTestData;

namespace ChatAvi;

public class AvatarRecoveryTests
{
    private const string Prefix = "/avatar/parameters/ChatAvi_";

    [Test]
    public void MonitorSkipsHistoryAndRecognizesOnlyCompletedLocalEntries()
    {
        var dir = Directory.CreateTempSubdirectory("ChatAvi-world-");
        try
        {
            const string header = "2026.12.14 21:55:40 Debug      -  [Behaviour] ";
            const string enter = header + "Finished entering world.\r\n";
            var log = Path.Combine(dir.FullName, "output_log_1.txt");
            File.WriteAllText(log, "2026.12.14 21:55:35 Debug      -  Advertising Service VRChat-Client-000000 of type OSCQuery on 54909\n" + enter);
            var monitor = new VrChatWorldMonitor(dir.FullName);
            Assert.That(monitor.Poll(), Is.EqualTo(WorldEvent.None));
            Assert.That(monitor.QueryPort, Is.EqualTo(54909));
            File.AppendAllText(log, header + "OnPlayerJoined\n" + header + "chat " + enter);
            Assert.That(monitor.Poll(), Is.EqualTo(WorldEvent.None));
            File.AppendAllText(log, header + "OnLeftRoom\n" + enter[..^2]);
            Assert.That(monitor.Poll(), Is.EqualTo(WorldEvent.Loading));
            File.AppendAllText(log, "\r\n");
            Assert.That(monitor.Poll(), Is.EqualTo(WorldEvent.Entered));
            File.AppendAllText(log, "unrelated\n");
            Assert.That(monitor.Poll(), Is.EqualTo(WorldEvent.None));
            File.WriteAllText(Path.Combine(dir.FullName, "output_log_2.txt"), enter);
            Assert.That(monitor.Poll(), Is.EqualTo(WorldEvent.Entered));
            Assert.That(monitor.Poll(), Is.EqualTo(WorldEvent.None));
        }
        finally { dir.Delete(true); }
    }

    [Test]
    public void SameAvatarRestoresOnlyChosenSettingsAndRetriesWithLatestEdits()
    {
        var sync = new AvatarRecovery();
        sync.AvatarChanged(42, 0);
        sync.Remember(SliderSignal.Mount, 2);
        sync.Remember(SliderSignal.Project, 1);
        sync.Remember(SliderSignal.Radius, 45);
        sync.Loading(5000);
        Assert.That(sync.AcceptInput(SliderSignal.Project, 0, 5005), Is.False);
        Assert.That(sync.TakeStep(6000, true), Is.EqualTo(RecoveryStep.None));
        Assert.That(sync.AvatarChanged(42, 8000), Is.False);
        sync.Entered(8200);
        Assert.That(sync.TakeStep(8300, false), Is.EqualTo(RecoveryStep.None));
        Assert.That(sync.TakeStep(8500, false), Is.EqualTo(RecoveryStep.Replay));
        Assert.That(sync.AcceptInput(SliderSignal.Radius, 5, 9300), Is.False);
        sync.Remember(SliderSignal.Project, 0);
        Assert.That(sync.TakeStep(10500, false), Is.EqualTo(RecoveryStep.Controls));
        Assert.That(Bytes(ChatPackets.Restore(sync.Settings)), Is.EqualTo(Bundle(
            Message(Prefix + "Root", 'F'), Message(Prefix + "Hand", 'i', 1),
            Message(Prefix + "Project", 'F'), Message(Prefix + "Radius", 'f', BitConverter.SingleToInt32Bits(.9f)))));
        Assert.That(sync.TakeStep(60000, false), Is.EqualTo(RecoveryStep.None));
        Assert.That(sync.AvatarChanged(43, 62000), Is.True);
        Assert.That(sync.Settings, Is.Empty);
    }

    [Test]
    public void DistinguishesExpressionsChangesFromStartupDefaults()
    {
        var sync = new AvatarRecovery();
        sync.Remember(SliderSignal.Accurate, 1);
        sync.AcceptInput(SliderSignal.Accurate, 0, 10);
        sync.Entered(600);
        sync.TakeStep(5000, false);
        Assert.That(sync.Settings[SliderSignal.Accurate], Is.EqualTo(1));
        sync.AcceptInput(SliderSignal.Accurate, 0, 6000);
        sync.TakeStep(8100, false);
        Assert.That(sync.Settings[SliderSignal.Accurate], Is.Zero);
    }

    [Test]
    public void SendOnlyRefreshIsBoundedAndNeverSendsDefaults()
    {
        var sync = new AvatarRecovery();
        Assert.That(sync.TakeStep(0, true), Is.EqualTo(RecoveryStep.None));
        sync.Remember(SliderSignal.Visible, 1);
        Assert.That(sync.TakeStep(15000, true), Is.EqualTo(RecoveryStep.Controls));
        Assert.That(sync.TakeStep(16000, true), Is.EqualTo(RecoveryStep.None));
        Assert.That(sync.TakeStep(30000, true), Is.EqualTo(RecoveryStep.Controls));
    }

    [Test]
    public void PanelFeedbackAndReceiverResetIgnoreChatTrafficAndDrop()
    {
        var changes = new List<(SliderSignal, int)>();
        ThemeSliderInput.Parse(Bundle(
            Message(Prefix + "Mount", 'i', 3), Message(Prefix + "HideLocal", 'T'),
            Message(Prefix + "Size", 'f', BitConverter.SingleToInt32Bits(6f/7)),
            Message(Prefix + "Dropped", 'T'), Message(Prefix + "Row", 'i', 253),
            Message(Prefix + "Row", 'i', 255)), (signal, value) => changes.Add((signal, value)));
        Assert.That(changes, Is.EqualTo(new[] { (SliderSignal.Mount, 3), (SliderSignal.HideLocal, 1),
            (SliderSignal.Size, 7), (SliderSignal.ReceiverReset, 0) }));
    }

    [Test]
    public void VisibleArtworkReplaysFromStartWithoutChangingItsGlyph()
    {
        bool used = true;
        using var stream = new StreamedEmotes(Path.GetTempPath(), _ => used, () => { });
        string? glyph = stream.PlatformIcon(ChatProviders.Twitch);
        Assert.That(glyph, Is.Not.Null);
        stream.Sent(stream.NextPlatform()!);
        for (int pass = 0; pass < 2; pass++)
        {
            stream.ReplayVisible();
            for (int i = 0; i < StreamedEmotes.Chunks; i++)
            {
                var part = stream.NextPlatform()!;
                Assert.That(part.Chunk, Is.EqualTo(i));
                stream.Sent(part);
            }
            Assert.That(stream.Pending, Is.False);
            Assert.That(stream.PlatformIcon(ChatProviders.Twitch), Is.EqualTo(glyph));
        }
        used = false;
        stream.ReplayVisible();
        Assert.That(stream.Pending, Is.False);
    }
}

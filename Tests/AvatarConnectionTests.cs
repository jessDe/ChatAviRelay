using System.Net;
using System.Text;
using System.Text.Json;
using ChatAvi.Osc;
using NUnit.Framework;
using static ChatAvi.OscTestData;

namespace ChatAvi;

internal sealed class AvatarConnectionTests
{
    [Test]
    public void SwitchAlwaysRequestsPublicChatAvi()
    {
        var bytes = Bytes(OscPacket.SwitchToChatAvi());
        Assert.That(bytes, Is.EqualTo(Encoding.ASCII.GetBytes("/avatar/change\0\0,s\0\0avtr_c1e4f213-fd13-483a-88e9-3be31807693e\0\0\0")));
    }

    [Test]
    public void IncomingAvatarChangesOnlyRecognizePublicChatAvi()
    {
        foreach (var (id, kind) in new[] { (ChatAvatars.PublicId, AvatarKind.Main), ("avtr_" + Guid.NewGuid(), AvatarKind.Other) })
        {
            var bytes = Encoding.ASCII.GetBytes("/avatar/change\0\0,s\0\0" + id + "\0\0\0");
            var changes = new List<(SliderSignal,int)>();
            ThemeSliderInput.Parse(bytes, (signal, value) => changes.Add((signal,value)));
            Assert.That(changes, Is.EqualTo(new[] { (SliderSignal.AvatarChanged, (int)kind) }));
        }
        Assert.That(Enum.GetValues<AvatarKind>().Where(ChatAvatars.Known), Is.EqualTo(new[] { AvatarKind.Main }));
        Assert.That(ChatAvatars.Identify("malformed"), Is.EqualTo(AvatarKind.Unknown));
    }

    private sealed class QueryHandler : HttpMessageHandler
    {
        internal string AvatarId = ChatAvatars.PublicId;
        internal int Calls;
        internal HttpStatusCode PickerStatus = HttpStatusCode.NotFound;
        internal string PickerType = "i";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Calls++;
            Assert.That(request.RequestUri!.Host, Is.EqualTo("127.0.0.1"));
            if (request.RequestUri.AbsolutePath == "/avatar/parameters/ChatAvi_Picker")
                return Task.FromResult(new HttpResponseMessage(PickerStatus)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        FULL_PATH = request.RequestUri.AbsolutePath, TYPE = PickerType
                    }))
                });
            string json = request.RequestUri.PathAndQuery switch
            {
                "/?HOST_INFO" => """{"NAME":"VRChat-Client-000000","OSC_PORT":9000}""",
                "/avatar/change" => JsonSerializer.Serialize(new { VALUE = new[] { AvatarId } }),
                _ => throw new AssertionException("Unexpected request")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Test]
    public async Task InitialAvatarQueryConfirmsTheOscDestination()
    {
        var handler = new QueryHandler();
        using var client = new HttpClient(handler);
        Assert.That(await VrChatAvatarQuery.Read(50123, 9999, client), Is.EqualTo(default(AvatarQueryResult)));
        Assert.That(handler.Calls, Is.EqualTo(1));
        Assert.That(await VrChatAvatarQuery.Read(50123, 9000, client), Is.EqualTo(new AvatarQueryResult(AvatarKind.Main, false)));
    }

    [TestCase(HttpStatusCode.OK, "i", true)]
    [TestCase(HttpStatusCode.OK, "f", false)]
    [TestCase(HttpStatusCode.ServiceUnavailable, "i", null)]
    public async Task FollowIsDetectedByControlInsteadOfBlueprint(HttpStatusCode status, string type, bool? available)
    {
        using var client = new HttpClient(new QueryHandler
        {
            AvatarId = "avtr_" + Guid.NewGuid(), PickerStatus = status, PickerType = type
        });
        var result = await VrChatAvatarQuery.Read(50123, 9000, client);
        Assert.That(result, Is.EqualTo(new AvatarQueryResult(AvatarKind.Other, available)));
    }

    [Test]
    public void ProfilesSurviveSettingsRoundTripAndCannotReplayActions()
    {
        var settings = JsonSerializer.Deserialize<RelaySettings>("""{"SwitchTarget":3}""")!;
        settings.AvatarProfiles["main"] = new(ChatTheme.Pixel, new()
        {
            [SliderSignal.Project] = 1, [SliderSignal.Size] = 9, [SliderSignal.Drag] = 1,
            [SliderSignal.Radius] = 41, [SliderSignal.ReceiverReset] = 0
        });
        var json = JsonSerializer.Serialize(settings);
        Assert.That(json, Does.Not.Contain("SwitchTarget"));
        var saved = JsonSerializer.Deserialize<RelaySettings>(json)!;
        var recovery = new AvatarRecovery();
        recovery.Load(saved.AvatarProfiles["main"]);
        Assert.That(recovery.Settings.Keys, Is.EquivalentTo(new[] { SliderSignal.Project, SliderSignal.Radius }));
    }

    [Test]
    public void SlowLoadRetriesStopWithFeedbackAndHaveADeadline()
    {
        var recovery = new AvatarRecovery();
        recovery.Entered(0);
        Assert.That(recovery.TakeStep(500, false, false), Is.EqualTo(RecoveryStep.Replay));
        Assert.That(recovery.TakeStep(2500, false, false), Is.EqualTo(RecoveryStep.None));
        Assert.That(recovery.TakeStep(10500, false, false), Is.EqualTo(RecoveryStep.Replay));
        Assert.That(recovery.TakeStep(20500, false, true), Is.EqualTo(RecoveryStep.None));
        Assert.That(recovery.TakeStep(50000, false, false), Is.EqualTo(RecoveryStep.None));
        recovery.Loading(50000);
        recovery.TakeStep(140000, false, false);
        Assert.That(recovery.TakeStep(141000, false, false), Is.EqualTo(RecoveryStep.Replay));
    }

    [Test]
    public void FirstLateResponseRequestsOneNewReplay()
    {
        var recovery = new AvatarRecovery();
        recovery.Entered(1000);
        Assert.That(recovery.TakeStep(1600, false, false), Is.EqualTo(RecoveryStep.Replay));
        recovery.Feedback(9200);
        recovery.Feedback(9250);
        Assert.That(recovery.TakeStep(9700, false, true), Is.EqualTo(RecoveryStep.Replay));
        recovery.Feedback(15000);
        Assert.That(recovery.TakeStep(16000, false, true), Is.EqualTo(RecoveryStep.None));
    }

    [Test]
    public void RapidEditsCoalesceToOneRetryWithTheLatestValue()
    {
        var recovery = new AvatarRecovery();
        recovery.Edited(SliderSignal.Size, 2, 1000);
        recovery.Edited(SliderSignal.Size, 8, 1600);
        Assert.That(recovery.TakeStep(2600, false), Is.EqualTo(RecoveryStep.None));
        Assert.That(recovery.TakeStep(3100, false), Is.EqualTo(RecoveryStep.Controls));
        Assert.That(recovery.Settings[SliderSignal.Size], Is.EqualTo(8));
        Assert.That(recovery.TakeStep(12000, false), Is.EqualTo(RecoveryStep.None));
    }

    [Test]
    public void MismatchedReturnValueTriggersOneCorrection()
    {
        var recovery = new AvatarRecovery();
        recovery.Remember(SliderSignal.Size, 5);
        Assert.That(recovery.AcceptInput(SliderSignal.Size, 3, 10), Is.False);
        Assert.That(recovery.TakeStep(520, false), Is.EqualTo(RecoveryStep.Controls));
        recovery.AcceptInput(SliderSignal.Size, 3, 600);
        Assert.That(recovery.TakeStep(1200, false), Is.EqualTo(RecoveryStep.None));
        Assert.That(recovery.AcceptInput(SliderSignal.Size, 5, 1201), Is.True);
    }

    [Test]
    public void SelectiveRowRepairRequiresAWorkingReturnPath()
    {
        var rows = new RowFeedback();
        for (int i = 0; i < 15; i++) rows.Sent(i, i * 1000);
        Assert.That(rows.TakeRepair(-1), Is.Null);
        Assert.That(rows.ExtraDelay(15000), Is.Zero);
        rows = new RowFeedback();
        for (int i = 0; i < 16; i++)
        {
            rows.Sent(i, 100 + 300 * i);
            if (i % 3 != 0) rows.Echo(i, 110 + 300 * i);
        }
        Assert.That(rows.ExtraDelay(5000), Is.Positive);
        var repair = rows.TakeRepair(0);
        Assert.That(repair, Is.Not.Null.And.Not.EqualTo(0));
        Assert.That(repair % 3, Is.Zero);
        Assert.That(rows.ExtraDelay(15000), Is.Zero);
    }

    [Test]
    public async Task LobbyHandoffWaitsForANewSnapshotAndLeavesManualRoomsAlone()
    {
        var discovery = new LobbyDiscovery(new LobbyOptions(Enabled:true));
        discovery.Automatic.UnionWith(["puck","taletrap"]);
        int old = discovery.WorldVersion;
        Assert.That(discovery.WorldChanged(true), Is.EquivalentTo(discovery.Automatic));
        Assert.That(discovery.Paused("puck"), Is.True);
        Assert.That(discovery.Paused("manual"), Is.False);
        discovery.WorldChanged(false);
        await discovery.Update(new("ready", Channels:["puck"]), 1000, null, CancellationToken.None);
        discovery.ConfirmWorld(old);
        Assert.That(discovery.Paused("puck"), Is.True);
        discovery.ConfirmWorld(discovery.WorldVersion);
        Assert.That(discovery.Paused("puck"), Is.False);
        Assert.That(discovery.Paused("taletrap"), Is.True);
        var keep = new LobbyDiscovery(new LobbyOptions(Leave:false));
        keep.Automatic.Add("puck");
        Assert.That(keep.WorldChanged(true), Is.Empty);
        Assert.That(keep.Paused("puck"), Is.False);
    }
}

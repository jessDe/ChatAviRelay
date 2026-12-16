using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using static ChatAvi.OscTestData;

namespace ChatAvi;

public class ThemeSliderTests
{
    private const string Toggle = "/avatar/parameters/ChatAvi_Slider";
    private const string Drag = "/avatar/parameters/ChatAvi_Drag";

    [Test]
    public void PickerAndSliderShareLabelsWithoutRenumberingTheWireProtocol()
    {
        Assert.That(PublicThemes.Labels, Is.EqualTo(new[]
        {
            "Classic", "Pixel", "Floating chat", "Channel tabs", "Nameplates", "IRC log"
        }));
        int[] savedIds = [0, 3, 4, 5, 6, 7];
        int[] wireCodes = [251, 254, 245, 246, 247, 248];
        for (int i = 0; i < savedIds.Length; i++)
        {
            var theme = PublicThemes.At(i);
            Assert.That((int)theme, Is.EqualTo(savedIds[i]));
            Assert.That(PublicThemes.IndexOf(theme), Is.EqualTo(i));
            Assert.That(FeedLayout.ThemeCode(theme), Is.EqualTo(wireCodes[i]));
        }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(8)]
    [TestCase(9)]
    [TestCase(999)]
    public void RetiredOrUnknownSavedThemesOpenOnClassic(int savedId)
    {
        int selected = PublicThemes.IndexOf((ChatTheme)savedId);
        Assert.That(selected, Is.Zero);
        Assert.That(PublicThemes.At(selected), Is.EqualTo(ChatTheme.Classic));
    }

    [Test]
    public void OnlyTheSixPublicStopsCanBeSelectedFromAnyStartingTheme()
    {
        var slider = new ThemeSlider();
        ChatTheme[] stops = [ChatTheme.Classic, ChatTheme.Pixel, ChatTheme.FloatingChat,
            ChatTheme.ChannelTabs, ChatTheme.Nameplates, ChatTheme.IrcLog];
        slider.Receive(SliderSignal.Visible,1,ChatTheme.Classic);
        foreach (var start in Enum.GetValues<ChatTheme>())
        {
            int origin = Math.Max(0,Array.IndexOf(stops,start));
            for (int delta = -5; delta <= 5; delta++)
            {
                Assert.That(slider.Receive(SliderSignal.Drag,delta + 6,start),Is.Null);
                var actual = slider.Receive(SliderSignal.Drag,0,start);
                Assert.That(actual,Is.EqualTo(stops[Math.Clamp(origin+delta,0,5)]));
                Assert.That(slider.Receive(SliderSignal.Drag,0,start),Is.Null);
            }
        }
    }

    [Test]
    public void ReleaseCommitsLastStopOnceAndHidingOrAvatarChangeCancelsIt()
    {
        var slider = new ThemeSlider();
        var applied = new List<ChatTheme>();
        void Read(SliderSignal signal, int value)
        {
            if (slider.Receive(signal,value,ChatTheme.Pixel) is {} next) applied.Add(next);
        }
        var press = Message(Drag,'i',11);
        var release = Message(Drag,'i',0);
        ThemeSliderInput.Parse(Bundle(Message(Toggle,'F'),press,release,Message(Toggle,'T'),press,Message(Drag,'i',8)),Read);
        Assert.That(applied,Is.Empty);
        ThemeSliderInput.Parse(Bundle(release,release,press,Message(Toggle,'F'),release),Read);
        Assert.That(slider.Visible,Is.False);
        ThemeSliderInput.Parse(Bundle(Message(Toggle,'i',1),Bundle(press,Message("/avatar/change",'s')),release),Read);
        Assert.That(slider.Visible,Is.False);
        ThemeSliderInput.Parse(Bundle(Message(Toggle,'f',BitConverter.SingleToInt32Bits(1)),press),Read);
        slider.CancelDrag();
        ThemeSliderInput.Parse(release,Read);
        Assert.That(applied,Is.EqualTo(new[]{ChatTheme.ChannelTabs}));
    }

    [Test]
    public void AlreadyVisibleRailIgnoresLegacyPaletteMessagesDuringAGrab()
    {
        var slider = new ThemeSlider();
        var themes = new List<ChatTheme>();
        void Read(SliderSignal signal, int value)
        {
            if (slider.Receive(signal,value,ChatTheme.Nameplates) is {} choice) themes.Add(choice);
        }
        var grab = Message(Drag,'i',3);
        var release = Message(Drag,'i',0);
        var reset = Message("/avatar/change",'s');
        const string light = "/avatar/parameters/ChatAvi_LightMode";
        ThemeSliderInput.Parse(Bundle(release,grab,Message(light,'T'),Message(Toggle,'T'),release,release),Read);
        Assert.That(slider.Visible, Is.True);
        ThemeSliderInput.Parse(Bundle(Message(Toggle,'F'),grab,release,Message(light,'F')),Read);
        Assert.That(slider.Visible, Is.False);
        ThemeSliderInput.Parse(Bundle(reset,grab,reset,release,grab,release),Read);
        Assert.That(themes,Is.EqualTo(new[]{ChatTheme.Pixel,ChatTheme.Pixel}));
        ThemeSliderInput.Parse(Bundle(Message(light, 'T'), Message(light, 'F')), (_, _) => Assert.Fail("Unexpected legacy input"));
    }

    [TestCase("9000:127.0.0.1:9069",9069)]
    [TestCase("9000:localhost:9123",9123)]
    [TestCase("9100:127.0.0.1:9069",null)]
    [TestCase("9000:192.168.1.1:9069",null)]
    [TestCase("9000:localhost:9000",null)]
    [TestCase("9000:localhost:0",null)]
    [TestCase("9000:localhost:65536",null)]
    [TestCase("9000:localhost",null)]
    public void ReturnPortIsForMatchingLocalClientOnly(string arg, int? expected)
    {
        string header = $"2026.12.13 19:29:24 Debug      -  Arg: --osc={arg}\r\n";
        Assert.That(VrChatOscPort.Parse(header,9000),Is.EqualTo(expected));
    }

    [Test]
    public void NewVrChatLaunchSupersedesPreviousPort()
    {
        var directory = Directory.CreateTempSubdirectory("ChatAvi-osc-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName,"output_log_2026-12-13_19-29-22.txt"),
                "Arg: --osc=9000:127.0.0.1:9069\n");
            Assert.That(VrChatOscPort.Detect(directory.FullName,9000),Is.EqualTo(9069));
            File.WriteAllText(Path.Combine(directory.FullName,"output_log_2026-12-13_20-00-00.txt"),
                new string(' ',9000)+"Arg: --osc=9000:localhost:9245");
            Assert.That(VrChatOscPort.Detect(directory.FullName,9000),Is.Null);
        }
        finally { directory.Delete(true); }
    }

    [Test]
    public void IndividualDisplayChangesMatchBothMenuAndPublishedAvatar()
    {
        var state = new ThemeSlider();
        foreach (bool slider in new[]{true,false})
        foreach (bool project in new[]{true,false})
        foreach (bool accurate in new[]{true,false})
        for (int radius=1; radius<=50; radius++)
        {
            void Change(SliderSignal expected, int setting)
            {
                var packet = Bytes(ChatPackets.Display(expected, setting));
                int signals = 0;
                ThemeSliderInput.Parse(packet, (signal, value) =>
                {
                    signals++;
                    Assert.That((signal, value), Is.EqualTo((expected, setting)));
                    state.Receive(signal, value, ChatTheme.Classic);
                });
                Assert.That(signals, Is.EqualTo(1));
            }
            Change(SliderSignal.Visible, slider ? 1 : 0);
            Change(SliderSignal.Project, project ? 1 : 0);
            Change(SliderSignal.Accurate, accurate ? 1 : 0);
            Change(SliderSignal.Radius, radius);
            Assert.That(state.Accurate, Is.EqualTo(accurate));
            Assert.That((state.Visible,state.Project,state.Radius), Is.EqualTo((slider,project,radius)));

            var layout = Osc.OscPacket.Bundle("ChatAvi_");
            ChatPackets.AddLayoutControls(layout, state.Visible, state.Project, state.Radius, state.Accurate);
            byte[] expected = Bundle(
                Message("/avatar/parameters/ChatAvi_20",'f',BitConverter.SingleToInt32Bits(slider ? 1f : -1f)),
                Message("/avatar/parameters/ChatAvi_21",'f',BitConverter.SingleToInt32Bits(!project ? -1f : accurate ? 1f : 0f)),
                Message("/avatar/parameters/ChatAvi_22",'f',BitConverter.SingleToInt32Bits(
                    (MathF.Round(radius*254f/50f)-127f)/127f)));
            Assert.That(Bytes(layout), Is.EqualTo(expected));
        }
    }

    [Test]
    public void PanelControlsNeverChangePlacementOrProjection()
    {
        const string prefix="/avatar/parameters/ChatAvi_";
        for (int mount=0; mount<4; mount++)
        for (int size=1; size<=8; size++)
        {
            bool hide=size%2==0;
            byte[] expected=Bundle(
                Message(prefix+"Root",mount==1?'T':'F'),
                Message(prefix+"Hand",'i',mount>1?mount-1:0),
                Message(prefix+"Size",'f',BitConverter.SingleToInt32Bits((size-1)/7f)),
                Message(prefix+"HideLocal",hide?'T':'F'));
            Assert.That(Bytes(ChatPackets.Panel(mount,size,hide)),Is.EqualTo(expected));
        }
    }

    [Test]
    public void ModeToggleDoesNotInterruptASliderGrab()
    {
        var slider=new ThemeSlider();
        slider.Receive(SliderSignal.Visible,1,ChatTheme.Classic);
        slider.Receive(SliderSignal.Drag,7,ChatTheme.Classic);
        slider.Receive(SliderSignal.Accurate,1,ChatTheme.Classic);
        Assert.That(slider.Receive(SliderSignal.Drag,0,ChatTheme.Classic),Is.EqualTo(ChatTheme.Pixel));
        slider.Receive(SliderSignal.AvatarChanged,0,ChatTheme.Classic);
        Assert.That(slider.Accurate,Is.False);
    }

    [Test]
    public void AlertCommandsUseOnlySpareCellsAndOrdinaryLayoutsDisarmThem()
    {
        foreach (var kind in Enum.GetValues<SupportBurst>())
        {
            var layout = Osc.OscPacket.Bundle("ChatAvi_");
            ChatPackets.AddCelebration(layout, kind, 8*255+211);
            int enabled = BitConverter.SingleToInt32Bits(kind == SupportBurst.None ? -1f : 1f);
            var fields = new List<byte[]> {
                Message("/avatar/parameters/ChatAvi_23",'f',BitConverter.SingleToInt32Bits((int)kind / 5f - 1f)),
                Message("/avatar/parameters/ChatAvi_24",'f',enabled),
                Message("/avatar/parameters/ChatAvi_25",'f',enabled) };
            if (kind != SupportBurst.None)
            {
                fields.Add(Message("/avatar/parameters/ChatAvi_26",'f',BitConverter.SingleToInt32Bits((9-127)/127f)));
                fields.Add(Message("/avatar/parameters/ChatAvi_27",'f',BitConverter.SingleToInt32Bits((211-127)/127f)));
            }
            var expected = Bundle(fields.ToArray());
            Assert.That(Bytes(layout), Is.EqualTo(expected));
        }
    }

    [Test]
    public void WorldProjectionIsIndependentOfTheSliderAndResetsWithTheAvatar()
    {
        var state = new ThemeSlider();
        const string projection = "/avatar/parameters/ChatAvi_Project";
        ChatTheme? committed = null;
        void Read(SliderSignal signal, int value)
        {
            var change = state.Receive(signal, value, ChatTheme.Classic);
            if (change.HasValue) committed = change;
        }
        ThemeSliderInput.Parse(Message(projection, 'T'), Read);
        Assert.That(state.AnyActive && state.Project && !state.Visible, Is.True);
        ThemeSliderInput.Parse(Bundle(Message(Toggle,'T'), Message(Drag,'i',8),
            Message(projection,'F'), Message(Drag,'i',0)), Read);
        Assert.That(state.Visible && !state.Project, Is.True);
        Assert.That(committed, Is.EqualTo(ChatTheme.FloatingChat));
        ThemeSliderInput.Parse(Bundle(Message(projection,'i',1), Message(Toggle,'F')), Read);
        Assert.That(state.Project && !state.Visible, Is.True);
        ThemeSliderInput.Parse(Message("/avatar/change",'s'), Read);
        Assert.That(state.AnyActive, Is.False);
    }

    [Test]
    public void RadiusSupportsAllFiftyMetresAndResetsBetweenAvatars()
    {
        const string address = "/avatar/parameters/ChatAvi_Radius";
        var state = new ThemeSlider();
        int reads=0;
        void Read(SliderSignal signal, int value)
        {
            reads++;
            state.Receive(signal, value, ChatTheme.Classic);
        }
        Assert.That(state.Radius, Is.EqualTo(5));
        for(int i=0;i<=50;i++)
        {
            ThemeSliderInput.Parse(Message(address,'f',BitConverter.SingleToInt32Bits(i/50f)), Read);
            Assert.That(state.Radius, Is.EqualTo(Math.Max(1,i)));
            Assert.That(state.AnyActive, Is.False);
        }
        foreach (float invalid in new[]{-1f, 1.1f, float.NaN, float.PositiveInfinity})
            ThemeSliderInput.Parse(Message(address,'f',BitConverter.SingleToInt32Bits(invalid)), Read);
        ThemeSliderInput.Parse(Message(address,'i',25), Read);
        Assert.That(reads, Is.EqualTo(51));
        ThemeSliderInput.Parse(Message("/avatar/parameters/ChatAvi_Project",'T'), Read);
        Assert.That(state.Project && state.Radius==50, Is.True);
        ThemeSliderInput.Parse(Message("/avatar/change",'s'), Read);
        Assert.That(state.Radius, Is.EqualTo(5));
    }

    [Test]
    public void IgnoresMalformedOrUnrelatedPackets()
    {
        var bundle = Bundle(Message(Drag,'i',8));
        BinaryPrimitives.WriteInt32BigEndian(bundle.AsSpan(16),int.MaxValue);
        byte[][] packets = [bundle,Message(Toggle,'i',2),Message(Drag,'i',12),Message(Drag,'i',-1),
            Message(Drag,'f',0),Message(Drag,'T'),Message(Drag+"2",'i',7),Message(Toggle,'F')[..^4],
            Message("/avatar/parameters/ChatAvi_20",'f',1),Message(Toggle,'f',BitConverter.SingleToInt32Bits(float.NaN)),
            Bundle(Bundle(Bundle(Bundle(Bundle(Message(Toggle,'T'))))))];
        foreach (var packet in packets)
            for(int i=0;i<=packet.Length;i++)
                ThemeSliderInput.Parse(packet.AsSpan(0,i),(_,_)=>Assert.Fail("Unexpected input"));
    }

    [Test]
    public async Task OnlyConfiguredPeerCanControlTheAvatar()
    {
        var peer = IPAddress.Parse("127.0.0.2");
        using var allowed = new UdpClient(new IPEndPoint(peer, 0));
        using var unrelated = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)probe.Client.LocalEndPoint!;
        probe.Close();
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new ThemeSliderInput(endpoint.Port, (_, value) => result.TrySetResult(value),
            error => result.TrySetException(error), peer);
        await unrelated.SendAsync(Message(Drag, 'i', 1), endpoint);
        await allowed.SendAsync(Message(Drag, 'i', 3), endpoint);
        Assert.That(await result.Task.WaitAsync(TimeSpan.FromSeconds(3)), Is.EqualTo(3));
    }

    [Test]
    public async Task LoopbackAcceptsMessagesAndReleasesPort()
    {
        using var sender = new UdpClient(AddressFamily.InterNetwork);
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var endpoint = (IPEndPoint)probe.Client.LocalEndPoint!;
        probe.Close();
        var received = new TaskCompletionSource<ChatTheme>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slider = new ThemeSlider();
        using (var input = new ThemeSliderInput(endpoint.Port, (signal, value) =>
        {
            if(slider.Receive(signal,value,ChatTheme.Nameplates) is {} choice) received.TrySetResult(choice);
        }, error=>received.TrySetException(error)))
        {
            await sender.SendAsync(Message(Toggle,'T'),endpoint);
            await sender.SendAsync(Bundle(Message(Drag,'i',3),Message(Drag,'i',0)),endpoint);
            Assert.That(await received.Task.WaitAsync(TimeSpan.FromSeconds(3)),Is.EqualTo(ChatTheme.Pixel));
        }
        using var rebound = new UdpClient(endpoint);
    }
}

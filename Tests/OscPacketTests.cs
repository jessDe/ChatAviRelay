using System.Net;
using System.Net.Sockets;
using ChatAvi.Osc;
using NUnit.Framework;
using static ChatAvi.OscTestData;

namespace ChatAvi;

internal sealed class OscPacketTests
{
    private const string Prefix = "/avatar/parameters/ChatAvi_";

    private static byte[] Cell(int index, int value) =>
        Message($"{Prefix}{index:D2}", 'f', BitConverter.SingleToInt32Bits((value - 127) / 127f));

    [Test]
    public void ChatPacketKeepsPrefixAndTintAfterTheGlyphs()
    {
        var history = new FeedHistory();
        var post = new ChatMessage("Alex", "Hello", "", "");
        var row = FeedLayout.Wrap(post).First();
        history.Append(row, post);
        int slot = history.SlotAt(FeedLayout.Rows - 1);

        var fields = new List<byte[]> { Message(Prefix + "Offset", 'i', history.Offset(slot)) };
        for (int i = 0; i < 27; i++) fields.Add(Cell(i, row.Glyphs[i]));
        fields.Add(Cell(27, row.Prefix));
        fields.Add(Cell(28, row.Tint));
        fields.Add(Message(Prefix + "Top", 'f', BitConverter.SingleToInt32Bits(history.Top / 127f)));
        fields.Add(Message(Prefix + "Row", 'i', slot));
        fields.Add(Message(Prefix + "Slot", 'i', slot));

        Assert.That(Bytes(ChatPackets.Feed(history, slot)), Is.EqualTo(Bundle(fields.ToArray())));
    }

    [Test]
    public void EmotePacketUsesSelectedChunkAndBank()
    {
        byte[] data = Enumerable.Range(0, 144).Select(i => (byte)i).ToArray();
        var tile = new StreamedEmotes.Packet(Bank: 2, Generation: 15, Chunk: 1, Data: data);
        var fields = new List<byte[]>();
        for (int i = 0; i < 24; i++) fields.Add(Cell(i, data[24 + i]));
        fields.Add(Cell(24, 15));  // Generation
        fields.Add(Cell(28, 160)); // Bank 2
        fields.Add(Message(Prefix + "Row", 'i', 24));
        fields.Add(Message(Prefix + "Slot", 'i', 24));

        Assert.That(Bytes(ChatPackets.Artwork(tile)), Is.EqualTo(Bundle(fields.ToArray())));
    }

    [Test]
    public void RadiusChangeClearsLegacyPaletteWithoutSwitchingProjection()
    {
        var packet = ChatPackets.Display(SliderSignal.Radius, 5);
        Assert.That(Bytes(packet), Is.EqualTo(Bundle(
            Message(Prefix + "LightMode", 'F'),
            Message(Prefix + "Radius", 'f', BitConverter.SingleToInt32Bits(0.1f)))));
    }

    [Test]
    public void PanelChangesOnlySendTheEditedControl()
    {
        Assert.That(Bytes(ChatPackets.Panel(mount: 3)), Is.EqualTo(Bundle(
            Message(Prefix + "Root", 'F'), Message(Prefix + "Hand", 'i', 2))));
        Assert.That(Bytes(ChatPackets.Panel(size: 8)), Is.EqualTo(Bundle(
            Message(Prefix + "Size", 'f', BitConverter.SingleToInt32Bits(1f)))));
        Assert.That(Bytes(ChatPackets.Panel(hide: false)), Is.EqualTo(Bundle(
            Message(Prefix + "HideLocal", 'F'))));
    }

    [Test]
    public void TrainUsesTheSameImageBankFormatAsAlerts()
    {
        var train = new HypeTrainStatus(1, .5, DateTimeOffset.UtcNow.AddMinutes(1));
        var active = ChatPackets.Train(train, [-1, 255 + 3]);
        Assert.That(Bytes(active), Is.EqualTo(Bundle(
            Cell(1, 127), Cell(2, 0), Cell(3, 0), Cell(4, 2), Cell(5, 3),
            Message(Prefix + "Row", 'i', 29), Message(Prefix + "Slot", 'i', 29))));
        Assert.That(Bytes(ChatPackets.Train(null, [])), Is.EqualTo(Bundle(
            Message(Prefix + "Row", 'i', 30), Message(Prefix + "Slot", 'i', 30))));
    }

    [TestCase("localhost", "127.0.0.1")]
    [TestCase("  LOCALHOST ", "127.0.0.1")]
    [TestCase("192.168.1.23", "192.168.1.23")]
    [TestCase("10.0.0.7", "10.0.0.7")]
    [TestCase("127.1", null)]
    [TestCase("0.0.0.0", null)]
    [TestCase("192.168.1.300", null)]
    [TestCase("192.168.1.23:9000", null)]
    [TestCase("255.255.255.255", null)]
    [TestCase("224.0.0.1", null)]
    [TestCase("::1", null)]
    [TestCase("", null)]
    public void DestinationRequiresDeviceAddress(string text, string? expected) =>
        Assert.That(OscSender.ParseAddress(text)?.ToString(), Is.EqualTo(expected));

    [Test]
    public async Task SenderCanSwitchAddressesWithoutChangingThePort()
    {
        using var first = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)first.Client.LocalEndPoint!).Port;
        var alternate = IPAddress.Parse("127.0.0.2");
        using var second = new UdpClient(new IPEndPoint(alternate, port));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sender = new OscSender(port);
        Assert.That(sender.Address, Is.EqualTo(IPAddress.Loopback));
        sender.Address = alternate;
        sender.Send(ChatPackets.Panel(0, 1, false));
        await second.ReceiveAsync(timeout.Token);
        Assert.That(first.Available, Is.Zero);
        sender.Address = IPAddress.Loopback;
        sender.Send(ChatPackets.Panel(0, 1, false));
        await first.ReceiveAsync(timeout.Token);
    }

    [Test]
    public async Task SharedSenderUsesTheSelectedPortAndSendsOnlyWrittenBytes()
    {
        using var first = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var second = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sender = new OscSender(((IPEndPoint)first.Client.LocalEndPoint!).Port);
        var packet = OscPacket.Bundle(capacity: 16); // Exercise buffer growth.
        packet.Add("ImageAvi_T012", -0.75f);
        packet.Add("ImageAvi_Commit", 3);
        sender.Send(packet);
        var image = await first.ReceiveAsync(timeout.Token);
        Assert.That(image.Buffer, Is.EqualTo(Bundle(
            Message("/avatar/parameters/ImageAvi_T012", 'f', BitConverter.SingleToInt32Bits(-.75f)),
            Message("/avatar/parameters/ImageAvi_Commit", 'i', 3))));

        sender.Port = ((IPEndPoint)second.Client.LocalEndPoint!).Port;
        var model = OscPacket.Bundle();
        model.Add("ModelAvi_B0", 255);
        model.Add("ModelAvi_Page", 10);
        sender.Send(model);
        var received = await second.ReceiveAsync(timeout.Token);
        Assert.That(received.Buffer, Is.EqualTo(Bundle(
            Message("/avatar/parameters/ModelAvi_B0", 'i', 255),
            Message("/avatar/parameters/ModelAvi_Page", 'i', 10))));
    }
}

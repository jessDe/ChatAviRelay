using NUnit.Framework;
using static ChatAvi.OscTestData;

namespace ChatAvi;

internal sealed class AttachmentTests
{
    private const string Prefix = "/avatar/parameters/ChatAvi_";

    [TestCase(1, FollowPoint.Head)]
    [TestCase(129, FollowPoint.LeftHand)]
    [TestCase(1234567890, FollowPoint.RightHand)]
    [TestCase(int.MaxValue, FollowPoint.Head)]
    public void BothLayoutsSurviveSignedEightBitSync(int id, FollowPoint point)
    {
        foreach (var slot in new[] { ChatPackets.LayoutA, ChatPackets.LayoutB })
        {
            var bytes = Bytes(ChatPackets.Feed(new FeedHistory(), slot, attachment: new(id, point)));
            int Read(int index)
            {
                var field = Message($"{Prefix}{index:D2}", 'f', 0);
                int start = bytes.AsSpan().IndexOf(field.AsSpan(0, field.Length - 4));
                Assert.That(start, Is.GreaterThanOrEqualTo(0));
                var value = System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(
                    bytes.AsSpan(start + field.Length - 4));
                Assert.That(value, Is.InRange(-1f, 0f));
                return 127 + (int)Math.Round(value * 127);
            }

            var header = Read(23);
            Assert.That(header >> 4, Is.EqualTo((int)point));
            var number = header & 15;
            for (int i = 24; i <= 27; i++) number = (number << 7) | Read(i);
            Assert.That(number, Is.EqualTo(id));
        }
    }

    [Test]
    public void BurstsAndOrdinaryRowsKeepTheirOriginalCells()
    {
        var feed = new FeedHistory();
        var alert = new ChatMessage("Alex", "Hello", "", "") { Burst = SupportBurst.Gift };
        var target = new PlayerAttachment(32, FollowPoint.LeftHand);
        foreach (var slot in new[] { 0, ChatPackets.LayoutB, ChatPackets.ClearSlot })
            Assert.That(Bytes(ChatPackets.Feed(feed, slot, alert: alert, attachment: target)),
                Is.EqualTo(Bytes(ChatPackets.Feed(feed, slot, alert: alert))));
        Assert.That(Bytes(ChatPackets.Feed(feed, ChatPackets.LayoutA, attachment: new(0, FollowPoint.Head))),
            Is.EqualTo(Bytes(ChatPackets.Feed(feed, ChatPackets.LayoutA))));
    }

    [Test]
    public void PickerIsAnIndependentLocalParameter()
    {
        foreach (var point in Enum.GetValues<FollowPoint>())
            Assert.That(Bytes(ChatPackets.Picker(point)), Is.EqualTo(Bundle(Message(Prefix + "Picker", 'i', (int)point))));
    }
}
using System.Buffers.Binary;
using System.Text;

namespace ChatAvi;

// Build expected OSC bytes without using the relay encoder.
internal static class OscTestData
{
    internal static byte[] Bytes(Osc.OscPacket packet) => packet.Buffer[..packet.Length];

    internal static byte[] Message(string address, char type, int value = 0)
    {
        int offset = (address.Length + 4) & ~3;
        byte[] bytes = new byte[offset + (type is 'T' or 'F' ? 4 : 8)];
        Encoding.ASCII.GetBytes(address, bytes);
        bytes[offset] = (byte)',';
        bytes[offset + 1] = (byte)type;
        if (type is not ('T' or 'F')) BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(offset + 4), value);
        return bytes;
    }

    internal static byte[] Bundle(params byte[][] children)
    {
        using var buffer = new MemoryStream();
        buffer.Write("#bundle\0"u8);
        buffer.Write([0,0,0,0,0,0,0,1]);
        var size = new byte[4];
        foreach (var child in children)
        {
            BinaryPrimitives.WriteInt32BigEndian(size, child.Length);
            buffer.Write(size);
            buffer.Write(child);
        }
        return buffer.ToArray();
    }
}

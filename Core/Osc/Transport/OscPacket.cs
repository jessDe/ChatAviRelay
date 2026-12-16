using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ChatAvi.Osc;

/// <summary>Writes VRChat avatar parameters in wire order, without allocating per value.</summary>
internal sealed class OscPacket
{
    private static readonly byte[] BundleTag = Encoding.ASCII.GetBytes("#bundle\0");
    private static readonly byte[] AddressRoot = Encoding.ASCII.GetBytes("/avatar/parameters/");
    private const int HeaderSize = 16;
    private readonly string _prefix;
    private byte[] _buffer;

    private OscPacket(string prefix, int capacity)
    {
        _prefix = prefix;
        _buffer = new byte[capacity];
    }

    internal byte[] Buffer => _buffer;
    internal int Length { get; private set; }

    internal static OscPacket SwitchToChatAvi()
    {
        // /avatar/change is a standalone string message, outside the
        // /avatar/parameters namespace used by chat bundles.
        var packet = new OscPacket("", 64);
        packet.WriteAscii("/avatar/change\0\0,s\0\0");
        packet.WriteAscii(ChatAvatars.PublicId);
        packet.Length = (packet.Length + 4) & ~3;
        return packet;
    }

    internal static OscPacket Bundle(string prefix = "", int capacity = 1472)
    {
        // Timetag 1 requests immediate execution. The last field often commits a row.
        var packet = new OscPacket(prefix, Math.Max(capacity, HeaderSize));
        BundleTag.CopyTo(packet.Buffer, 0);
        packet.Buffer[HeaderSize - 1] = 1;
        packet.Length = HeaderSize;
        return packet;
    }

    internal void Add(string parameter, bool value) => Write(parameter, value ? 'T' : 'F', 0);
    internal void Add(string parameter, int value) => Write(parameter, 'i', value);
    internal void Add(string parameter, float value) => Write(parameter, 'f', FloatBits(value));

    private void Write(string parameter, char type, int bits)
    {
        // OSC strings are null-terminated and padded to four bytes. Appending
        // into unused, zero-filled storage supplies the terminators and padding.
        int addressSize = (AddressRoot.Length + _prefix.Length + parameter.Length + 4) & ~3;
        bool hasValue = type == 'i' || type == 'f';
        int messageSize = addressSize + (hasValue ? 8 : 4);
        int required = Length + 4 + messageSize;
        if (required > _buffer.Length) Array.Resize(ref _buffer, Math.Max(required, _buffer.Length * 2));

        WriteInt(messageSize);
        int start = Length;
        AddressRoot.CopyTo(_buffer, Length);
        Length += AddressRoot.Length;
        if (_prefix.Length != 0) WriteAscii(_prefix);
        WriteAscii(parameter);
        Length = start + addressSize;
        _buffer[Length++] = (byte)',';
        _buffer[Length++] = (byte)type;
        Length += 2;
        if (hasValue) WriteInt(bits);
    }

    private void WriteAscii(string text) =>
        Length += Encoding.ASCII.GetBytes(text, 0, text.Length, _buffer, Length);

    private void WriteInt(int value)
    {
        _buffer[Length++] = (byte)(value >> 24);
        _buffer[Length++] = (byte)(value >> 16);
        _buffer[Length++] = (byte)(value >> 8);
        _buffer[Length++] = (byte)value;
    }

#if NETFRAMEWORK
    // .NET Framework 4.8 lacks BitConverter.SingleToInt32Bits.
    [StructLayout(LayoutKind.Explicit)]
    private struct FloatValue
    {
        [FieldOffset(0)] internal float Number;
        [FieldOffset(0)] internal int Bits;
    }

    private static int FloatBits(float value) => new FloatValue { Number = value }.Bits;
#else
    private static int FloatBits(float value) => BitConverter.SingleToInt32Bits(value);
#endif
}

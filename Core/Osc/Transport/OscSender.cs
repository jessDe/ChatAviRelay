using System;
using System.Net;
using System.Net.Sockets;

namespace ChatAvi.Osc;

/// <summary>One VRChat UDP endpoint per sender. Each packet is a single datagram.</summary>
internal sealed class OscSender : IDisposable
{
    internal const int DefaultPort = 9000;
    private readonly IPEndPoint _target;
    private readonly UdpClient _udp;

    internal OscSender(int port = DefaultPort)
    {
        _target = new IPEndPoint(IPAddress.Loopback, port);
        _udp = new UdpClient();
    }

    internal IPAddress Address { get => _target.Address; set => _target.Address = value; }
    internal bool IsLocal => IPAddress.IsLoopback(Address);
    internal string Destination => _target.ToString();

    // IPAddress.TryParse alone accepts shortened, hexadecimal and octal forms.
    // Require an explicit unicast IPv4 address before forwarding chat.
    internal static IPAddress? ParseAddress(string? text)
    {
        string input = text?.Trim() ?? "";
        if (input.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return IPAddress.Loopback;
        if (!IPAddress.TryParse(input, out var address) || address.AddressFamily != AddressFamily.InterNetwork
            || address.ToString() != input || address.GetAddressBytes()[0] is 0 or >= 224) return null;
        return address;
    }

    internal int Port { get => _target.Port; set => _target.Port = value; }

    internal void Send(OscPacket packet) => _udp.Send(packet.Buffer, packet.Length, _target);

    public void Dispose() => _udp.Dispose();
}

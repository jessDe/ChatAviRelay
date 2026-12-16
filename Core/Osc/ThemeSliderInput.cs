using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace ChatAvi;

internal sealed class ThemeSliderInput : IDisposable
{
    public const int DefaultPort = 9001;
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly CancellationTokenSource _stop = new();

    internal IPAddress LocalAddress { get; }
    internal IPAddress Peer { get; }

    public ThemeSliderInput(int port, Action<SliderSignal, int> receive, Action<SocketException> failed,
        IPAddress? peer = null)
    {
        try
        {
            Peer = peer ?? IPAddress.Loopback;
            LocalAddress = ReturnAddress(Peer);
            _socket.Bind(new IPEndPoint(LocalAddress, port));
            _ = Listen(receive, failed, _stop.Token);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Ask Windows which interface routes to this device without transmitting
    // a packet. Keep the listener off unrelated adapters, including VPNs.
    private static IPAddress ReturnAddress(IPAddress peer)
    {
        if (IPAddress.IsLoopback(peer)) return IPAddress.Loopback;
        using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        route.Connect(peer, Osc.OscSender.DefaultPort);
        return ((IPEndPoint)route.LocalEndPoint!).Address;
    }

    private async Task Listen(Action<SliderSignal, int> receive, Action<SocketException> failed, CancellationToken token)
    {
        byte[] buffer = new byte[65536];
        EndPoint source = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (!token.IsCancellationRequested)
            {
                // VRChat can send from an ephemeral port. Match the configured
                // device address before parsing any controls or avatar changes.
                var packet = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, source, token).ConfigureAwait(false);
                if (packet.RemoteEndPoint is IPEndPoint sender && sender.Address.Equals(Peer))
                    Parse(buffer.AsSpan(0, packet.ReceivedBytes), receive);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        catch (SocketException ex) { if (!token.IsCancellationRequested) failed(ex); }
    }

    // Only the row selector is needed for delivery feedback. Ignore the much
    // higher volume of glyph and artwork cell echoes without allocating strings.
    internal static void Parse(ReadOnlySpan<byte> data, Action<SliderSignal, int> receive, int depth = 0)
    {
        if (data.Length < 8 || data.Length % 4 != 0 || depth > 4) return;
        if (data.StartsWith("#bundle\0"u8))
        {
            if (data.Length < 16) return;
            data = data[16..];
            while (data.Length >= 4)
            {
                int size = BinaryPrimitives.ReadInt32BigEndian(data);
                if (size <= 0 || size > data.Length - 4 || size % 4 != 0) return;
                Parse(data.Slice(4, size), receive, depth + 1);
                data = data[(size + 4)..];
            }
            return;
        }
        int end = data.IndexOf((byte)0);
        if (end < 0) return;
        var address = data[..end];
        var args = data[((end + 4) & ~3)..];
        if (address.SequenceEqual("/avatar/change"u8) && args.Length >= 8 && args.StartsWith(",s\0\0"u8))
        {
            int length = args[4..].IndexOf((byte)0);
            if (length < 0) return;
            if (length > 64) return;
            var kind = ChatAvatars.Identify(System.Text.Encoding.ASCII.GetString(args.Slice(4, length)));
            receive(SliderSignal.AvatarChanged, (int)kind);
            return;
        }
        if (address.SequenceEqual("/avatar/parameters/ChatAvi_Row"u8))
        {
            // 255 is the receiver's startup value. Chat and artwork never send it.
            if (args.Length != 8 || !args.StartsWith(",i\0\0"u8)) return;
            int row = BinaryPrimitives.ReadInt32BigEndian(args[4..]);
            if (row == 255) receive(SliderSignal.ReceiverReset, 0);
            else if (row is >= 0 and < FeedLayout.Rows) receive(SliderSignal.Row, row);
            return;
        }
        if (address.SequenceEqual("/avatar/parameters/ChatAvi_Mount"u8))
        {
            if (args.Length != 8 || !args.StartsWith(",i\0\0"u8)) return;
            int mount = BinaryPrimitives.ReadInt32BigEndian(args[4..]);
            if (mount is >= 0 and <= 3) receive(SliderSignal.Mount, mount);
            return;
        }
        bool panelSize = address.SequenceEqual("/avatar/parameters/ChatAvi_Size"u8);
        if (panelSize || address.SequenceEqual("/avatar/parameters/ChatAvi_Radius"u8))
        {
            if (args.Length != 8 || !args.StartsWith(",f\0\0"u8)) return;
            float dial = BinaryPrimitives.ReadSingleBigEndian(args[4..]);
            if (!(dial is >= 0 and <= 1)) return;
            if (panelSize) receive(SliderSignal.Size, 1 + (int)MathF.Round(dial * 7));
            else receive(SliderSignal.Radius, Math.Max(1, (int)MathF.Floor(dial * ThemeSlider.MaxRadius + .5f)));
            return;
        }
        bool hidden = address.SequenceEqual("/avatar/parameters/ChatAvi_HideLocal"u8);
        bool project = address.SequenceEqual("/avatar/parameters/ChatAvi_Project"u8);
        bool accurate = address.SequenceEqual("/avatar/parameters/ChatAvi_Accurate"u8);
        bool toggle = hidden || accurate || project || address.SequenceEqual("/avatar/parameters/ChatAvi_Slider"u8);
        if (!toggle && !address.SequenceEqual("/avatar/parameters/ChatAvi_Drag"u8)) return;
        int value;
        if (args.Length == 8 && args.StartsWith(",i\0\0"u8))
            value = BinaryPrimitives.ReadInt32BigEndian(args[4..]);
        else if (toggle && args.SequenceEqual(",T\0\0"u8)) value = 1;
        else if (toggle && args.SequenceEqual(",F\0\0"u8)) value = 0;
        else if (toggle && args.Length == 8 && args.StartsWith(",f\0\0"u8))
        {
            float flag = BinaryPrimitives.ReadSingleBigEndian(args[4..]);
            if (flag != 0 && flag != 1) return;
            value = (int)flag;
        }
        else return;
        if (value >= 0 && value <= (toggle ? 1 : 11))
            receive(hidden ? SliderSignal.HideLocal : accurate ? SliderSignal.Accurate : project ? SliderSignal.Project :
                toggle ? SliderSignal.Visible : SliderSignal.Drag, value);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _socket.Dispose();
        _stop.Dispose();
    }
}

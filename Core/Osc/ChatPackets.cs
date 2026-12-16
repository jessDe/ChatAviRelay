using System.Globalization;
using ChatAvi.Osc;

namespace ChatAvi;

/// <summary>Maps the chat avatar protocol to OSC. Row and Slot commit the preceding cells.</summary>
internal static class ChatPackets
{
    private const string Prefix = "ChatAvi_";
    private static readonly string[] Cells = Enumerable.Range(0, 29)
        .Select(index => index.ToString("D2", CultureInfo.InvariantCulture)).ToArray();

    internal const int ClearSlot = 254;
    internal const int LayoutA = 252, LayoutB = 253;
    internal const int TrainActive = 29, TrainEnd = 30;

    internal static OscPacket Feed(FeedHistory history, int slot, PollFeed? poll = null,
        ChatTheme theme = ChatTheme.Classic, ThemeSlider? display = null, ChatMessage? alert = null,
        PlayerAttachment attachment = default, byte[]? frameGlyphs = null)
    {
        var packet = OscPacket.Bundle(Prefix);
        (FeedRow Row, int Offset) ReadRow(int index) =>
            poll?.Read(history, index) ?? (history.Lines[index], history.Offset(index));

        if (slot < FeedLayout.Rows)
        {
            var (row, offset) = ReadRow(slot);
            var glyphs = frameGlyphs ?? row.Glyphs;
            packet.Add("Offset", offset);
            for (int i = 0; i < FeedLayout.Columns; i++)
                AddCell(packet, i, glyphs[i]);
            AddCell(packet, 27, row.Prefix);
            AddCell(packet, 28, row.Tint);
        }
        else if (slot is LayoutA or LayoutB)
        {
            for (int i = 0; i < FeedLayout.Rows; i++)
            {
                var (row, offset) = ReadRow(i);
                AddCell(packet, i, offset + (row == FeedRow.Blank ? 32 : 0));
            }
            AddLayoutControls(packet, display?.Visible ?? false, display?.Project ?? false,
                display?.Radius ?? ThemeSlider.DefaultRadius, display?.Accurate ?? false);
            var burst = alert?.Burst ?? SupportBurst.None;
            if (attachment.Active && burst == SupportBurst.None)
                AddAttachment(packet, attachment);
            else
                AddCelebration(packet, burst, alert?.BurstSlot ?? -1);
            AddCell(packet, 28, FeedLayout.ThemeCode(theme));
        }
        packet.Add("Top", history.Top / 127f);
        return Commit(packet, slot, slot < FeedLayout.Rows ? slot : slot - LayoutA + FeedLayout.Rows);
    }

    // Local expression parameter. The FX controller also checks IsLocal.
    internal static OscPacket Picker(FollowPoint point)
    {
        var packet = OscPacket.Bundle(Prefix, 96);
        packet.Add("Picker", (int)point);
        return packet;
    }

    // Ordinary layouts reuse the five burst cells. Seven-bit digits never
    // raise either burst flag, and a burst leaves the last attachment latched.
    private static void AddAttachment(OscPacket packet, PlayerAttachment target)
    {
        AddCell(packet, 23, ((int)target.Point << 4) | (target.PlayerId >> 28));
        for (int i = 0; i < 4; i++)
            AddCell(packet, 24 + i, (target.PlayerId >> (21 - 7 * i)) & 127);
    }

    internal static OscPacket Artwork(StreamedEmotes.Packet tile)
    {
        var packet = OscPacket.Bundle(Prefix);
        for (int i = 0; i < StreamedEmotes.ChunkSize; i++)
            AddCell(packet, i, tile.Data[tile.Offset + i]);
        AddCell(packet, 24, tile.Generation);
        AddCell(packet, 28, tile.Selector);
        return Commit(packet, tile.Command, tile.Command);
    }

    internal static OscPacket Train(HypeTrainStatus? train, int[] seats)
    {
        var packet = OscPacket.Bundle(Prefix, 768);
        if (train == null) return Commit(packet, TrainEnd, TrainEnd);

        AddCell(packet, 1, (int)Math.Round(train.Progress * 254));
        for (int i = 0; i < seats.Length; i++)
            AddImage(packet, 2 + 2 * i, seats[i]);
        return Commit(packet, TrainActive, TrainActive);
    }

    // VRChat can remember a mount or visibility that the relay hasn't seen.
    // Leave those parameters alone when a different control changes.
    internal static OscPacket Panel(int? mount = null, int? size = null, bool? hide = null)
    {
        var packet = OscPacket.Bundle(Prefix, 208);
        if (mount is int position)
        {
            packet.Add("Root", position == 1);
            packet.Add("Hand", position is 2 or 3 ? position - 1 : 0);
        }
        if (size is int step) packet.Add("Size", (Math.Clamp(step, 1, 8) - 1) / 7f);
        if (hide is bool hidden) packet.Add("HideLocal", hidden);
        return packet;
    }

    internal static OscPacket Display(SliderSignal signal, int value)
    {
        var packet = OscPacket.Bundle(Prefix, 128);
        // Older avatars can still have the former light palette saved in VRChat.
        packet.Add("LightMode", false);
        AddDisplay(packet, signal, value);
        return packet;
    }

    internal static OscPacket Restore(IReadOnlyDictionary<SliderSignal, int> settings)
    {
        int? Read(SliderSignal key) => settings.TryGetValue(key, out int value) ? value : null;
        var packet = Panel(Read(SliderSignal.Mount), Read(SliderSignal.Size),
            Read(SliderSignal.HideLocal) is int hide ? hide == 1 : null);
        foreach (var (signal, value) in settings)
            if (signal is SliderSignal.Visible or SliderSignal.Project or SliderSignal.Accurate or SliderSignal.Radius)
                AddDisplay(packet, signal, value);
        return packet;
    }

    private static void AddDisplay(OscPacket packet, SliderSignal signal, int value)
    {
        switch (signal)
        {
            case SliderSignal.Visible: packet.Add("Slider", value == 1); break;
            case SliderSignal.Project: packet.Add("Project", value == 1); break;
            case SliderSignal.Accurate: packet.Add("Accurate", value == 1); break;
            case SliderSignal.Radius:
                packet.Add("Radius", Math.Clamp(value, 1, ThemeSlider.MaxRadius) / (float)ThemeSlider.MaxRadius);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(signal));
        }
    }

    // Cell 21 carries off, Lite or Accurate. Radius uses the full signed float range.
    internal static void AddLayoutControls(OscPacket packet, bool slider, bool project, int radius, bool accurate)
    {
        packet.Add(Cells[20], slider ? 1f : -1f);
        packet.Add(Cells[21], !project ? -1f : accurate ? 1f : 0f);
        int reach = (int)Math.Round(Math.Clamp(radius, 1, ThemeSlider.MaxRadius) * 254d / ThemeSlider.MaxRadius);
        AddCell(packet, 22, reach);
    }

    // Both flags must be set so text and streamed pixels cannot trigger alerts.
    internal static void AddCelebration(OscPacket packet, SupportBurst burst, int slot)
    {
        float enabled = burst == SupportBurst.None ? -1f : 1f;
        packet.Add(Cells[23], (int)burst / 5f - 1f);
        packet.Add(Cells[24], enabled);
        packet.Add(Cells[25], enabled);
        if (burst != SupportBurst.None)
            AddImage(packet, 26, slot < ChatArtwork.StreamBase ? slot : -1);
    }

    // A one-based bank reserves zero for "no image".
    private static void AddImage(OscPacket packet, int index, int slot)
    {
        AddCell(packet, index, slot < 0 ? 0 : 1 + slot / ChatArtwork.Radix);
        AddCell(packet, index + 1, slot < 0 ? 0 : slot % ChatArtwork.Radix);
    }

    private static void AddCell(OscPacket packet, int index, int value) =>
        packet.Add(Cells[index], (value - 127) / 127f);

    private static OscPacket Commit(OscPacket packet, int row, int slot)
    {
        packet.Add("Row", row);
        packet.Add("Slot", slot);
        return packet;
    }
}

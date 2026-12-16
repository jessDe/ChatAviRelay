namespace ChatAvi;

internal enum WorldEvent { None, Loading, Entered }

// Watch only new log records. Joining the room happens before the avatar is
// usable, so wait for VRChat's final world-entry marker before replaying OSC.
internal sealed class VrChatWorldMonitor(string directory)
{
    private string? file;
    private long position;
    private bool initialized;
    internal int QueryPort { get; private set; }

    private void ReadService(ReadOnlySpan<byte> line)
    {
        if (line.Length < 20 || !line[19..].StartsWith(" Debug      -  Advertising Service VRChat-Client-"u8)) return;
        ReadOnlySpan<byte> marker = " of type OSCQuery on "u8;
        int index = line.IndexOf(marker);
        if (index >= 0 && ushort.TryParse(line[(index + marker.Length)..], out var port)) QueryPort = port;
    }

    internal WorldEvent Poll()
    {
        try
        {
            string? latest = Directory.EnumerateFiles(directory, "output_log_*.txt").Max(StringComparer.Ordinal);
            if (latest == null) { initialized = true; return WorldEvent.None; }
            using var stream = File.Open(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long end = stream.Length;
            if (!initialized || latest != file || end < position)
            {
                file = latest;
                QueryPort = 0;
                var header = new byte[Math.Min(end, 128 * 1024)];
                stream.ReadExactly(header);
                ReadOnlySpan<byte> startup = header;
                foreach (var range in startup.Split((byte)'\n')) ReadService(startup[range].TrimEnd((byte)'\r'));
                position = initialized ? 0 : end;
                initialized = true;
            }
            if (end == position) return WorldEvent.None;

            // Re-read a short overlap for split writes. Keep only the file
            // offset between polls, never player names, room IDs or log text.
            long start = Math.Max(0, Math.Max(position - 128, end - 2 * 1024 * 1024));
            stream.Position = start;
            var bytes = new byte[end - start];
            stream.ReadExactly(bytes);
            var result = WorldEvent.None;
            ReadOnlySpan<byte> data = bytes;
            foreach (var range in data.Split((byte)'\n'))
            {
                if (range.End.Value == data.Length || start + range.End.Value < position) continue;
                var line = data[range].TrimEnd((byte)'\r');
                if (line.Length < 20 || line[4] != '.' || line[10] != ' ') continue;
                ReadService(line);
                var marker = line[19..];
                if (marker.SequenceEqual(" Debug      -  [Behaviour] Finished entering world."u8))
                    result = WorldEvent.Entered;
                else if (marker.SequenceEqual(" Debug      -  [Behaviour] OnLeftRoom"u8) ||
                         marker.SequenceEqual(" Debug      -  [Behaviour] Successfully joined room"u8))
                    result = WorldEvent.Loading;
            }
            position = end;
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return WorldEvent.None;
        }
    }
}

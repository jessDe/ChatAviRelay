using System.Globalization;

namespace ChatAvi;

internal static class VrChatOscPort
{
    // Only consider a local VRChat instance listening on the relay's configured send port.
    // Never use a launch argument to redirect the outgoing chat or listen on a LAN interface.
    internal static int? Parse(string header, int sendPort)
    {
        const string marker = "Arg: --osc=";
        int? result = null;
        foreach (var line in header.AsSpan().EnumerateLines())
        {
            int start = line.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0) continue;
            var parts = line[(start + marker.Length)..].Trim().ToString().Split(':');
            result = null;
            if (parts.Length == 3 &&
                ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var input) &&
                input == sendPort && input != 0 &&
                (parts[1] == "127.0.0.1" || parts[1].Equals("localhost", StringComparison.OrdinalIgnoreCase)) &&
                ushort.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var output) &&
                output > 0 && output != input)
                result = output;
        }
        return result;
    }

    internal static string LogDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "AppData", "LocalLow", "VRChat", "VRChat");

    internal static int? Detect(string directory, int sendPort)
    {
        try
        {
            var latest = Directory.EnumerateFiles(directory, "output_log_*.txt").Max(StringComparer.Ordinal);
            if (latest == null) return null;
            // Read only the startup header. Never load the session or keep a log open.
            using var stream = File.Open(latest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            Span<char> header = stackalloc char[8192];
            int length = reader.ReadBlock(header);
            return Parse(header[..length].ToString(), sendPort);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

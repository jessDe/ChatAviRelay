using System.ComponentModel;
using System.Diagnostics;

namespace ChatAvi;

internal enum ClientStatus { Checking, Running, Stopped, Unavailable }

internal static class VrChatClient
{
    // A previous session's log survives exit. Only check for the actual game
    // process, independently of OSC, the launcher and the active avatar.
    internal static ClientStatus CheckLocal()
    {
        try
        {
            var processes = Process.GetProcessesByName("VRChat");
            foreach (var process in processes) process.Dispose();
            return processes.Length > 0 ? ClientStatus.Running : ClientStatus.Stopped;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return ClientStatus.Unavailable;
        }
    }
}

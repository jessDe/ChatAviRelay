using Microsoft.UI.Xaml;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private CancellationTokenSource? _updateCheck;

    internal async Task CheckForUpdatesAsync()
    {
        if (RelayRelease.FromAssembly(typeof(App).Assembly) is not { } release || Environment.ProcessPath is not { } executable)
            return;

        string label = $"Build {release.Build} · ";
        UpdateStatus.Text = label + "Checking GitHub for updates…";
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        _updateCheck = stop;
        try
        {
            using var http = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(5),
                MaxResponseContentBufferSize = 2 * 1024 * 1024
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ChatAvi-Relay/" + release.Build);
            var updater = new RelayUpdater(http);
            // Hashing, decompression and file replacement must stay off the chat dispatcher.
            var installed = await Task.Run(() => updater.CheckAsync(release, executable, stop.Token), stop.Token);
            if (_closing) return;
            if (installed == null)
            {
                UpdateStatus.Text = label + "Automatic updates on";
                return;
            }

            UpdateNotice.Text = UpdateStatus.Text = $"Relay {installed} installed. Restart when ready to use it.";
            UpdateNotice.Visibility = Visibility.Visible;
        }
        catch (Exception error)
        {
            if (_closing) return;
            UpdateStatus.Text = label + (error switch
            {
                UnauthorizedAccessException => "Move the relay to a writable folder to update.",
                InvalidDataException => "Update verification failed. Keeping the current build.",
                _ => "Update unavailable. Will retry on next launch."
            });
        }
        finally
        {
            _updateCheck = null;
        }
    }
}

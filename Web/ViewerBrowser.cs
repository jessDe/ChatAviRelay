using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace ChatAvi;

/// <summary>Owns a single viewer's WebView2 lifetime, including failed starts and retries.</summary>
internal sealed class ViewerBrowser(Panel host, string profile, double height, TimeSpan retryDelay)
{
    internal async Task WatchAsync(Action opening, Func<CoreWebView2, Task> observe,
        Action<Exception> failed, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                opening();
                await OpenAsync(observe, stop);
            }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { failed(ex.GetBaseException()); }
            await Task.Delay(retryDelay, stop);
        }
    }

    internal async Task OpenAsync(Func<CoreWebView2, Task> observe, CancellationToken stop)
    {
        var browser = new WebView2 { Height = height };
        try
        {
            host.Children.Add(browser);
            var options = new CoreWebView2EnvironmentOptions { Language = "en-US" };
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, profile, options)
                .AsTask().WaitAsync(stop);
            await browser.EnsureCoreWebView2Async(environment).AsTask().WaitAsync(stop);
            var core = browser.CoreWebView2;
            core.IsMuted = true;
            core.DownloadStarting += (_, args) => args.Cancel = true;
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            await observe(core);
        }
        finally
        {
            host.Children.Remove(browser);
            browser.Close();
        }
    }
}

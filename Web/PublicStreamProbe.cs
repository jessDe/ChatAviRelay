using Microsoft.UI.Xaml.Controls;

namespace ChatAvi;

// A probe has no chat sink and cannot forward page contents. Use a short-lived
// guest browser only for sites without the batch Twitch check.
internal sealed class PublicStreamProbe(Panel host, RelayPaths paths)
{
    private static readonly string Script = RelayResources.ReadText("Sources.LiveStatus.js");

    internal async Task<bool?> Check(ChatTarget target, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var provider = target.Provider;
        var expected = LobbyChannel.StreamPage(target);
        var browser = new ViewerBrowser(host, paths.PublicPages(provider), 360, TimeSpan.Zero);
        bool? result = null;
        await browser.OpenAsync(async core =>
        {
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !provider.Owns(uri)) e.Cancel = true;
            };
            core.Navigate(expected.AbsoluteUri);
            while (true)
            {
                await Task.Delay(750, token);
                if (!Uri.TryCreate(core.Source, UriKind.Absolute, out var page) || !Matches(target, expected, page)) continue;
                string state = await core.ExecuteScriptAsync(Script).AsTask().WaitAsync(token);
                if (core.Source != page.AbsoluteUri || state is not ("true" or "false")) continue;
                result = state == "true";
                return;
            }
        }, token);
        return result;
    }

    private static bool Matches(ChatTarget target, Uri expected, Uri page)
    {
        if (!target.Provider.Owns(page) || expected.IdnHost != page.IdnHost) return false;
        if (target.Provider == ChatProviders.YouTube)
        {
            if (ChatProviders.VideoId(target.Address)) return ChatProviders.Parse(page.AbsoluteUri) == target;
            return target.Provider.Match(expected, page) == ViewerPage.ResolveVideo;
        }
        return target.Provider.Match(expected, page) == ViewerPage.Chat;
    }
}

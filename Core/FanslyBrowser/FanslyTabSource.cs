using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChatAvi;

// Each manually selected room has its own local listener and short-lived pairing
// code. The browser sends the same chat batches as WebView2, never its login.
internal sealed class FanslyTabSource(ChatTarget target, ViewerFeed feed, Action<string?> pairing) : IChatSource
{
    private readonly string _key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private const string Waiting = "Waiting for the Fansly browser tab.";

    internal static void ExportExtension(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var name in new[] { "manifest.json", "open.js", "share.html", "share.js" })
        {
            string content = RelayResources.ReadText("FanslyBrowser." + name);
            if (name == "share.js")
                content = content.Replace("/*READER*/ null", ViewerReader.Script(ChatProviders.Fansly, "streamArt"));
            File.WriteAllText(Path.Combine(folder, name), content);
        }
    }

    private static HttpListener OpenListener(out int port)
    {
        // Other rooms and local apps can be using ports in this range.
        for (int attempt = 1; ; attempt++)
        {
            port = RandomNumberGenerator.GetInt32(49152, 65536);
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/chatavi/");
            try
            {
                listener.Start();
                return listener;
            }
            catch (HttpListenerException)
            {
                listener.Close();
                // HTTP.sys can report a busy or reserved port as a sharing violation.
                // Retry a new port and surface the last error if binding keeps failing.
                if (attempt >= 8) throw;
            }
        }
    }

    public async Task Listen(ChatSink sink, CancellationToken stop)
    {
        if (target.Provider != ChatProviders.Fansly) throw new ArgumentException("Expected a Fansly channel.");
        stop.ThrowIfCancellationRequested();
        using var listener = OpenListener(out int port);
        pairing($"{port}-{_key}");
        sink.Status(Waiting);
        try
        {
            var incoming = listener.GetContextAsync();
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await incoming.WaitAsync(TimeSpan.FromSeconds(15), stop); }
                catch (TimeoutException)
                {
                    sink.Status(Waiting);
                    continue;
                }
                using var response = context.Response;
                try
                {
                    response.StatusCode = await Receive(context.Request, sink, stop);
                    if (response.StatusCode == 204) response.Headers["X-ChatAvi-Art"] = feed.StreamArt ? "1" : "0";
                    response.ContentLength64 = 0;
                    response.Close();
                }
                catch (Exception ex) when (ex is IOException or HttpListenerException)
                {
                    // Closing a browser tab during a request must not stop the room.
                }
                incoming = listener.GetContextAsync();
            }
        }
        finally { pairing(null); }
    }

    private async Task<int> Receive(HttpListenerRequest request, ChatSink sink, CancellationToken stop)
    {
        if (request.RemoteEndPoint == null || !IPAddress.IsLoopback(request.RemoteEndPoint.Address) ||
            request.HttpMethod != "POST" || request.RawUrl != "/chatavi/" ||
            request.Headers["X-ChatAvi-Key"] != _key) return 403;
        if (!string.Equals(request.Headers["X-ChatAvi-Room"], target.Page.AbsolutePath,
            StringComparison.OrdinalIgnoreCase)) return 409;
        if (request.ContentLength64 is < 0 or > 1_000_000) return 413;
        if (request.ContentLength64 == 0) return 204;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        ViewerBatch? batch;
        try
        {
            batch = await JsonSerializer.DeserializeAsync<ViewerBatch>(request.InputStream, ViewerReader.Json, timeout.Token);
        }
        catch (JsonException) { return 400; }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return 408; }
        stop.ThrowIfCancellationRequested();
        if (batch?.Rows is not { Length: <= 128 } rows) return 400;
        if (batch.State == "ready") feed.DeliverMedia(batch.Media);
        if (batch.State == "ready")
            foreach (var row in rows)
                if (row != null) feed.Deliver(row, sink);
        sink.Status(batch.State switch
        {
            "ready" => "Reading browser chat",
            "action" => "Complete sign-in or consent in your browser.",
            _ => "Browser paired. Waiting for live chat."
        });
        return 204;
    }
}

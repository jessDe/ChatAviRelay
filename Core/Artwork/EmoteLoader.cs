using System.Drawing;
using System.Net;
using System.Security.Cryptography;

namespace ChatAvi;

internal sealed record EmoteSource(string Provider, string Id, string Url, string? FallbackUrl = null, string? LargeUrl = null)
{
    internal bool IsPlatform => Provider == "platform";
    internal bool IsIcon => IsPlatform || Provider == "channel";
    internal byte[]? Frame { get; private init; }

    internal static EmoteSource FromFrame(byte[] pixels)
    {
        string id = Convert.ToHexString(SHA256.HashData(pixels));
        return new EmoteSource("fansly", id, "frame:" + id) { Frame = pixels };
    }

    internal static bool ValidId(string? id) => id is { Length: > 0 and <= 100 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}

/// <summary>Loads static images and encodes them off the UI thread. The scheduler owns slot assignment.</summary>
internal sealed class EmoteLoader(HttpClient http, string directory)
{
    internal async Task<byte[]> ReadPixels(EmoteSource source, bool high, CancellationToken cancel)
    {
        var cache = new EmoteTileCache(directory, source.Provider, source.Id, high);
        var (cached, legacy) = await cache.LoadAsync(cancel);
        if (cached != null) return cached;

        byte[] pixels;
        try
        {
            using var stream = source.Frame != null || source.Provider == "verified" ? null :
                new MemoryStream(await Download(source, high, cancel));
            using var image = source.Frame != null ? FromPixels(source.Frame) :
                stream == null ? VerifiedBadge() : Image.FromStream(stream);
            if (image.Width > 1024 || image.Height > 1024) throw new InvalidDataException("Emote dimensions exceed 1024.");
            using var profile = source.Provider == "channel" ? RoundProfile(image) : null;
            pixels = high ? HighQualityTile.Encode(profile ?? image, cancel) : StreamTile.Encode(profile ?? image);
        }
        catch (Exception ex) when (legacy != null && !cancel.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException or ArgumentException or InvalidDataException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        { return legacy; }
        await cache.SaveAsync(pixels, cancel);
        return pixels;
    }

    private static Bitmap FromPixels(byte[] frame)
    {
        const int side = 64;
        if (frame.Length != side * side * 4) throw new InvalidDataException("Invalid frame size.");
        var image = new Bitmap(side, side);
        var data = image.LockBits(new Rectangle(0, 0, side, side), System.Drawing.Imaging.ImageLockMode.WriteOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try { System.Runtime.InteropServices.Marshal.Copy(frame, 0, data.Scan0, frame.Length); }
        finally { image.UnlockBits(data); }
        return image;
    }

    // Fansly draws this as two font glyphs, so there is no image URL to load.
    private static Bitmap VerifiedBadge()
    {
        var image = new Bitmap(64, 64);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var blue = new SolidBrush(Color.FromArgb(38, 155, 255));
        for (int i = 0; i < 10; i++)
        {
            double angle = i * Math.PI / 5;
            graphics.FillEllipse(blue, 21 + 20 * (float)Math.Cos(angle), 21 + 20 * (float)Math.Sin(angle), 22, 22);
        }
        graphics.FillEllipse(blue, 9, 9, 46, 46);
        using var pen = new Pen(Color.White, 8);
        graphics.DrawLines(pen, new Point[] { new(16, 31), new(28, 43), new(48, 20) });
        return image;
    }

    private static Bitmap RoundProfile(Image image)
    {
        const int size = 96;
        var result = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(result);
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        using var brush = new TextureBrush(image);
        float scale = size / (float)Math.Min(image.Width, image.Height);
        using var transform = new System.Drawing.Drawing2D.Matrix(scale, 0, 0, scale,
            (size - image.Width * scale) / 2, (size - image.Height * scale) / 2);
        brush.Transform = transform;
        graphics.FillEllipse(brush, 0, 0, size, size);
        return result;
    }

    private async Task<byte[]> Download(EmoteSource source, bool high, CancellationToken cancel)
    {
        var urls = new[] { high ? source.LargeUrl : null, source.Url, source.FallbackUrl }.OfType<string>().Distinct().ToArray();
        for (int i = 0; i < urls.Length - 1; i++)
        {
            try { return await http.GetByteArrayAsync(urls[i], cancel); }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
        }
        return await http.GetByteArrayAsync(urls[^1], cancel);
    }
}

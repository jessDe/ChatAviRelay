using System.Drawing;

namespace ChatAvi;

internal static partial class FeedLayout
{
    private static readonly byte[,] Widths = LoadWidths();

    public static Bitmap Image(string name)
    {
        using var stream = RelayResources.Open(name + ".png");
        using var source = new Bitmap(stream);
        return new Bitmap(source);
    }

    private static byte[,] LoadWidths()
    {
        using var image = Image("Advances");
        var widths = new byte[256, 3];
        // The atlas stores regular, bold and pixel font advances in RGB order.
        for (int glyph = 0; glyph < widths.GetLength(0); glyph++)
        {
            var pixel = image.GetPixel(glyph, 0);
            widths[glyph, 0] = pixel.R;
            widths[glyph, 1] = pixel.G;
            widths[glyph, 2] = pixel.B;
        }

        return widths;
    }

    public static float Advance(byte glyph, bool bold) => Widths[glyph, bold ? 1 : 0] * .4f;
    internal static float PixelAdvance(byte glyph) => Widths[glyph, 2] * 1.5f;

    internal static int RowHeight(FeedRow line, ChatTheme theme)
    {
        if (line.IsContinuation || line.NameLength == 0) return 22;
        int spacing = theme switch
        {
            ChatTheme.Bubbles => 8,
            ChatTheme.LightCards => 22,
            ChatTheme.Nameplates => 24,
            ChatTheme.MangaBalloons => 29,
            ChatTheme.Newsprint => 21,
            _ => 0
        };
        return (spacing > 8 && line.SenderOnly ? 0 : 22) + spacing;
    }

    public static Color ColorOf(byte tint, bool lightMode)
    {
        double r = (tint / 36) / 5.0, g = (tint / 6 % 6) / 5.0, b = (tint % 6) / 5.0;
        double brightness = .2126 * r * r + .7152 * g * g + .0722 * b * b;
        double scale = Math.Sqrt(Math.Min(1, .16 / Math.Max(.001, brightness)));
        double lift = Math.Clamp((.27 - brightness) / Math.Max(.001, 1 - brightness), 0, 1);
        int Channel(double v) => (int)Math.Round(255 * (lightMode ? v * scale : Math.Sqrt(v * v * (1 - lift) + lift)));
        return Color.FromArgb(Channel(r), Channel(g), Channel(b));
    }

    public static IEnumerable<FeedRow> Wrap(ChatMessage message, ChatTheme theme = ChatTheme.Classic, string previousOrigin = "") =>
        WrapPost(message, theme, previousOrigin, Advance, slot => ChatArtwork.Current.At(slot).Width);
}

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ChatAvi;

// The six existing OSC packets carry 144 base-255 digits. The first 16 hold
// the palette and layout. The remaining 128 hold either 256 indexed texels or
// 64 independent 3x3 blocks. StreamPixels.cginc reads the same layout.
internal static partial class StreamTile
{
    private const int ReferenceSide = 96;

    internal static Color[] Raster(Image source, int side)
    {
        using var small = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            float scale = Math.Min(side / (float)source.Width, side / (float)source.Height);
            float w = source.Width * scale, h = source.Height * scale;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new RectangleF((side - w) / 2, (side - h) / 2, w, h));
        }
        var result = new Color[side * side];
        for (int p = 0; p < result.Length; p++) result[p] = small.GetPixel(p % side, p / side);
        return result;
    }

    internal static int Quantize(Color c) => Quantize(c.R, c.G, c.B, c.A);

    internal static byte[] Encode(Image source)
    {
        var reference = Raster(source, ReferenceSide);
        var best = Candidate(source, 16)!;
        long error = Error(best, reference);
        foreach (int side in new[] { 24, 28, 32 })
        {
            var next = Candidate(source, side);
            if (next == null) continue;
            long score = Error(next, reference);
            if (score < error) { best = next; error = score; }
        }
        return best;
    }

    private static byte[]? Candidate(Image source, int side)
    {
        var colors = Array.ConvertAll(Raster(source, side), Quantize);
        if (side == 16) return Encode16(colors);
        int left = side, top = side, right = -1, bottom = -1;
        for (int i = 0; i < colors.Length; i++)
        {
            if (colors[i] == Transparent) continue;
            int x = i % side / 3, y = i / side / 3;
            left = Math.Min(left, x); top = Math.Min(top, y);
            right = Math.Max(right, x); bottom = Math.Max(bottom, y);
        }
        int width = right - left + 1;
        if (right < 0 || width * (bottom - top + 1) > 64) return null;

        var palette = Palette(colors);
        var data = new byte[Length];
        for (int i = 1; i < palette.Length; i++) data[i] = (byte)palette[i];
        var distances = new int[Transparent + 1, palette.Length];
        for (int c = 0; c <= Transparent; c++)
            for (int i = 0; i < palette.Length; i++) distances[c, i] = Distance(c, palette[i]);

        data[0] = (byte)(((side - 24) / 4) * 16 + width);
        data[15] = (byte)(left + top * 12);
        Span<int> block = stackalloc int[9];
        int offset = 16;
        for (int by = top; by <= bottom; by++)
        for (int bx = left; bx <= right; bx++)
        {
            for (int i = 0; i < 9; i++)
            {
                int x = bx * 3 + i % 3, y = by * 3 + i / 3;
                block[i] = x < side && y < side ? colors[y * side + x] : Transparent;
            }
            int packed = PackBlock(block, distances);
            data[offset++] = (byte)(packed % 255);
            data[offset++] = (byte)(packed / 255);
        }
        return data;
    }

    private static int PackBlock(ReadOnlySpan<int> colors, int[,] distances)
    {
        int first = 0, second = 0, bestError = int.MaxValue;
        int count = distances.GetLength(1);
        for (int a = 0; a < count && bestError > 0; a++)
        for (int b = a; b < count && bestError > 0; b++)
        {
            int error = 0;
            foreach (int c in colors) error += Math.Min(distances[c, a], distances[c, b]);
            if (error < bestError) { first = a; second = b; bestError = error; }
        }

        // Swapping endpoints makes texel 8 select the first endpoint. This
        // leaves exactly eight selector bits and fits even when the mask is 255.
        if (distances[colors[8], second] < distances[colors[8], first]) (first, second) = (second, first);
        int mask = 0;
        for (int i = 0; i < 8; i++)
            if (distances[colors[i], second] < distances[colors[i], first]) mask |= 1 << i;
        return ((first + 15 * second) << 8) | mask;
    }

    internal static int Side(byte[] data) => data[0] == 0 ? 16 : 24 + 4 * (data[0] >> 4);

    private static int Index(byte[] data, int x, int y)
    {
        if (data[0] == 0)
        {
            int pair = data[16 + (y * 16 + x) / 2];
            return (x & 1) == 0 ? pair % 15 : pair / 15;
        }
        int width = data[0] & 15, bx = x / 3 - data[15] % 12, by = y / 3 - data[15] / 12;
        int block = by * width + bx;
        if (bx < 0 || bx >= width || by < 0 || block >= 64) return 0;
        int address = 16 + 2 * block;
        int packed = data[address] + 255 * data[address + 1];
        int pairIndex = packed >> 8, bit = y % 3 * 3 + x % 3;
        return ((packed & 255) & (1 << bit)) == 0 ? pairIndex % 15 : pairIndex / 15;
    }

    internal static bool Valid(byte[] data)
    {
        if (data.Length != Length || data.AsSpan().Contains((byte)255)) return false;
        if (data.AsSpan(1, 14).ContainsAnyExceptInRange((byte)0, (byte)215)) return false;
        if (data[0] == 0) return data[15] == 0 && !data.AsSpan(16).ContainsAnyExceptInRange((byte)0, (byte)224);
        int side = Side(data), width = data[0] & 15, blocks = (side + 2) / 3;
        if (side > 32 || width == 0 || data[15] % 12 + width > blocks || data[15] / 12 >= blocks) return false;
        for (int i = 16; i < Length; i += 2)
            if (data[i] + 255 * data[i + 1] >= 225 * 256) return false;
        return true;
    }

    private static Color Pixel(byte[] data, int x, int y)
    {
        int i = Index(data, x, y), c = data[i];
        return i == 0 ? Color.FromArgb(0, 0, 0, 0) : Color.FromArgb(c / 36 * 51, c / 6 % 6 * 51, c % 6 * 51);
    }

    internal static Bitmap Preview(byte[] data)
    {
        int side = Side(data);
        var image = new Bitmap(side, side);
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++) image.SetPixel(x, y, Pixel(data, x, y));
        return image;
    }

    // Compare each reconstruction at the same size, composited over both
    // black and white so losing a transparent edge counts on either chat theme.
    private static long Error(byte[] data, Color[] reference)
    {
        int side = Side(data);
        var pixels = new Color[side * side];
        for (int p = 0; p < pixels.Length; p++) pixels[p] = Pixel(data, p % side, p / side);
        static int Channel(int v, int alpha, int w, int opacity)
        {
            int dark = (v * alpha + 127) / 255 - (w * opacity + 127) / 255;
            int light = dark + opacity - alpha;
            return dark * dark + light * light;
        }
        long error = 0;
        for (int y = 0; y < ReferenceSide; y++)
        for (int x = 0; x < ReferenceSide; x++)
        {
            var a = reference[y * ReferenceSide + x];
            var b = pixels[((2 * y + 1) * side / (2 * ReferenceSide)) * side + (2 * x + 1) * side / (2 * ReferenceSide)];
            error += 3 * Channel(a.R, a.A, b.R, b.A) + 4 * Channel(a.G, a.A, b.G, b.A) + 2 * Channel(a.B, a.A, b.B, b.A);
        }
        return error;
    }
}

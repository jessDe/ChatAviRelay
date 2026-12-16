using System.Drawing;
using System.Numerics;
using System.Text.RegularExpressions;

namespace ChatAvi;

// Each 32px quadrant occupies one existing 144-byte cache bank. A 4x4 block
// selects two local palette colors and a 16-bit pixel pattern from the table.
internal static class HighQualityTile
{
    internal const int Length = 4 * StreamTile.Length;
    private const int Header = 240;
    private static readonly int[] Masks = ReadMasks();

    private static int[] ReadMasks()
    {
        string masks = RelayResources.ReadText("HqEmoteMasks");
        return Regex.Matches(masks, @"0x[0-9A-F]{4}")
            .Select(m => Convert.ToInt32(m.Value, 16)).ToArray();
    }

    internal static byte[] Encode(Image image, CancellationToken token)
    {
        var colors = Array.ConvertAll(StreamTile.Raster(image, 64), StreamTile.Quantize);
        var data = new byte[Length];
        var quad = new int[32 * 32];
        var sums = new int[4 * 16 * 16];
        for (int q = 0; q < 4; q++)
        {
            for (int y = 0; y < 32; y++)
                Array.Copy(colors, ((q / 2) * 32 + y) * 64 + q % 2 * 32, quad, y * 32, 32);
            var palette = StreamTile.Palette(quad, 15);
            var costs = new int[StreamTile.Transparent + 1, palette.Length];
            for (int c = 0; c <= StreamTile.Transparent; c++)
                for (int i = 0; i < palette.Length; i++) costs[c,i] = StreamTile.Distance(c, palette[i]);
            int start = q * StreamTile.Length;
            data[start] = (byte)(Header + q);
            for (int i = 1; i < palette.Length; i++) data[start + i] = (byte)palette[i];
            for (int block = 0; block < 64; block++)
            {
                token.ThrowIfCancellationRequested();
                int address = start + 16 + 2 * block;
                (data[address], data[address + 1]) = FitBlock(quad, block, costs, sums);
            }
        }
        return data;
    }

    private static (byte Pair, byte Pattern) FitBlock(int[] quad, int block, int[,] costs, int[] sums)
    {
        int count = costs.GetLength(1);
        Span<int> totals = stackalloc int[16];
        totals.Clear();
        // For each four-pixel row precompute the cost of each subset. This
        // lets every pattern choose its best two endpoints independently.
        for (int y = 0; y < 4; y++)
        {
            int row = ((block / 8) * 4 + y) * 32 + (block % 8) * 4;
            for (int subset = 1; subset < 16; subset++)
            {
                int prev = (y * 16 + (subset & (subset - 1))) * 16;
                int dest = (y * 16 + subset) * 16;
                int c = quad[row + BitOperations.TrailingZeroCount((uint)subset)];
                for (int i = 0; i < count; i++) sums[dest + i] = sums[prev + i] + costs[c,i];
            }
            for (int i = 0; i < count; i++) totals[i] += sums[(y * 16 + 15) * 16 + i];
        }

        int best = int.MaxValue, pair = 0, pattern = 0;
        for (int p = 0; p < Masks.Length && best != 0; p++)
        {
            int mask = Masks[p];
            int a = (mask & 15) * 16, b = 256 + ((mask >> 4) & 15) * 16;
            int c = 512 + ((mask >> 8) & 15) * 16, d = 768 + (mask >> 12) * 16;
            int low = 0, high = 0, lowCost = int.MaxValue, highCost = int.MaxValue;
            for (int i = 0; i < count; i++)
            {
                int on = sums[a+i] + sums[b+i] + sums[c+i] + sums[d+i];
                int off = totals[i] - on;
                if (on < highCost) { highCost = on; high = i; }
                if (off < lowCost) { lowCost = off; low = i; }
            }
            if (lowCost + highCost >= best) continue;
            best = lowCost + highCost;
            // A solid block uses pattern zero. This also keeps 0xff off the wire.
            pair = low == high ? low : low + 16 * high;
            pattern = low == high ? 0 : p;
        }
        return ((byte)pair, (byte)pattern);
    }

    internal static bool Valid(byte[] data)
    {
        if (data.Length != Length || data.AsSpan().Contains((byte)255)) return false;
        for (int q = 0; q < 4; q++)
        {
            int start = q * StreamTile.Length;
            if (data[start] != Header + q ||
                data.AsSpan(start + 1, 15).ContainsAnyExceptInRange((byte)0, (byte)215)) return false;
        }
        return true;
    }

    internal static Bitmap Preview(byte[] data)
    {
        var image = new Bitmap(64, 64);
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++)
        {
            int start = (y / 32 * 2 + x / 32) * StreamTile.Length;
            int address = start + 16 + 2 * ((y % 32 / 4) * 8 + x % 32 / 4);
            int bit = (y % 4) * 4 + x % 4;
            int pair = data[address];
            int i = ((Masks[data[address+1]] >> bit) & 1) == 0 ? pair & 15 : pair >> 4;
            if (i == 0) continue;
            int color = data[start+i];
            image.SetPixel(x, y, Color.FromArgb(color / 36 * 51, color / 6 % 6 * 51, color % 6 * 51));
        }
        return image;
    }
}

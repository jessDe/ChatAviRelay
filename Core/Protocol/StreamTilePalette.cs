using System;
using System.Collections.Generic;
using System.Linq;

namespace ChatAvi
{
    // The Unity tester and relay use the same palette for the avatar's 16-pixel tile format.
    internal static partial class StreamTile
    {
        internal const int Length = 144, Transparent = 216;

        internal static int Quantize(int r, int g, int b, int a) => a < 72 ? Transparent :
            ((r + 25) / 51) * 36 + ((g + 25) / 51) * 6 + (b + 25) / 51;

        internal static int Distance(int a, int b)
        {
            if (a == b) return 0;
            if (a == Transparent || b == Transparent) return 512;
            int r = a / 36 - b / 36, g = a / 6 % 6 - b / 6 % 6, blue = a % 6 - b % 6;
            return 3 * r * r + 4 * g * g + 2 * blue * blue;
        }

        internal static int[] Palette(int[] colors, int opaqueColors = 14)
        {
            var counts = new int[Transparent + 1];
            foreach (int c in colors) counts[c]++;
            var palette = new List<int> { Transparent };
            var remaining = Enumerable.Range(0, Transparent).Where(i => counts[i] > 0).ToList();
            var nearest = Enumerable.Repeat(1, Transparent).ToArray();
            while (palette.Count <= opaqueColors && remaining.Count > 0)
            {
                int best = remaining[0];
                foreach (int c in remaining)
                    if (counts[c] * nearest[c] > counts[best] * nearest[best]) best = c;
                palette.Add(best);
                remaining.Remove(best);
                foreach (int c in remaining)
                {
                    int distance = Distance(c, best);
                    nearest[c] = palette.Count == 2 ? distance : Math.Min(nearest[c], distance);
                }
            }
            return palette.ToArray();
        }

        internal static byte[] Encode16(int[] colors)
        {
            var palette = Palette(colors);
            var data = new byte[Length];
            for (int i = 1; i < palette.Length; i++) data[i] = (byte)palette[i];
            var nearest = new int[Transparent + 1];
            for (int c = 0; c < nearest.Length; c++)
                for (int i = 1; i < palette.Length; i++)
                    if (Distance(c, palette[i]) < Distance(c, palette[nearest[c]])) nearest[c] = i;
            for (int i = 0; i < colors.Length; i += 2)
                data[16 + i / 2] = (byte)(nearest[colors[i]] + 15 * nearest[colors[i + 1]]);
            return data;
        }
    }
}

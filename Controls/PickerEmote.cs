using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ChatAvi;

public sealed partial class PickerEmote
{
    private readonly Bitmap atlas;
    internal BakedIcon Icon { get; }
    internal PickerEmote(BakedIcon icon, Bitmap atlas) { Icon = icon; this.atlas = atlas; }
    public string Name => Icon.Name;
    public double Width => 52.0 * Icon.Width / Math.Max(Icon.Width, Icon.Height);
    public double Height => 52.0 * Icon.Height / Math.Max(Icon.Width, Icon.Height);

    // GridView requests thumbnails as it realizes cells. Recycled cells release their images.
    public WriteableBitmap Thumbnail
    {
        get
        {
            var region = Rectangle.Round(ChatArtwork.Current.IconSource(Icon.Slot));
            var source = new WriteableBitmap(region.Width, region.Height);
            var bits = atlas.LockBits(region, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                using var output = source.PixelBuffer.AsStream();
                int stride = region.Width * 4;
                var row = new byte[stride];
                for (int y = 0; y < region.Height; y++)
                {
                    Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, stride);
                    output.Write(row);
                }
            }
            finally { atlas.UnlockBits(bits); }
            source.Invalidate();
            return source;
        }
    }
}

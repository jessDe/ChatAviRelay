namespace ChatAvi;

// Only an explicit resize changes the saved dimensions. A smaller window may
// temporarily constrain the preview, including when moving between displays.
internal readonly record struct PreviewSize(double? Width, double? Height)
{
    internal const int SectionColumnsWidth = 656;
    internal static bool IsStacked(double width) => width < 714;

    internal double Resolve(double width, double height)
    {
        if (IsStacked(width))
        {
            double available = Math.Max(0, height - 220);
            return Math.Clamp(Height ?? Math.Round(height * 7 / 17), Math.Min(154, height / 3), Math.Max(available, height / 3));
        }

        // The default leaves space for two settings columns and their padding.
        double automatic = Math.Min(Math.Round(width / 3), width - SectionColumnsWidth - 48);
        return Math.Clamp(Width ?? Math.Clamp(automatic, 294, 640), 242, width - 380);
    }

    internal PreviewSize WithSize(bool stacked, double? size) =>
        stacked ? this with { Height = size } : this with { Width = size };
}

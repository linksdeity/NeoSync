namespace NeoSync.App;

/// <summary>Color roles from a Windows 2000 Appearance scheme, named after its registry values.</summary>
internal sealed record ClassicPalette(
    Color ActiveTitle,
    Color GradientActiveTitle,
    Color InactiveTitle,
    Color GradientInactiveTitle,
    Color TitleText,
    Color InactiveTitleText,
    Color ButtonFace,
    Color ButtonShadow,
    Color ButtonHilight,
    Color ButtonDkShadow,
    Color ButtonText,
    Color Window,
    Color WindowText,
    Color Hilight,
    Color HilightText,
    Color Menu,
    Color MenuText,
    Color MenuHilight,
    Color GrayText,
    Color InfoWindow,
    Color InfoText,
    Color HotTrackingColor,
    Color Scrollbar,
    Color ScrollThumb)
{
    /// <summary>Parses roles in declaration order as "R G B" triples, except ScrollThumb, which
    /// classic schemes draw with ButtonShadow.</summary>
    public static ClassicPalette Parse(params string[] colors)
    {
        Color[] c = colors.Select(ParseColor).ToArray();
        if (c.Length != 23) throw new ArgumentException("Expected 23 classic color roles.", nameof(colors));
        return new(c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7], c[8], c[9], c[10], c[11], c[12],
            c[13], c[14], c[15], c[16], c[17], c[18], c[19], c[20], c[21], c[22], c[7]);
    }

    private static Color ParseColor(string value)
    {
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Color.FromArgb(byte.Parse(parts[0]), byte.Parse(parts[1]), byte.Parse(parts[2]));
    }
}

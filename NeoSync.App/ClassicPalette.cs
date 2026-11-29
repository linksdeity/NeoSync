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
    /// <summary>The scheme's desktop color. When set, text areas (the editor and file list) use
    /// it instead of Window, with black or white text, whichever reads better.</summary>
    public Color? Desktop { get; init; }

    public Color TextAreaBack => Desktop ?? Window;
    public Color TextAreaText => Desktop is { } d ? ReadableTextOn(d) : WindowText;
    public Color TextAreaGrayText => Desktop is null ? GrayText : Blend(TextAreaBack, TextAreaText, 0.6);

    public static Color Blend(Color a, Color b, double amount) => Color.FromArgb(
        (int)Math.Round(a.R + (b.R - a.R) * amount),
        (int)Math.Round(a.G + (b.G - a.G) * amount),
        (int)Math.Round(a.B + (b.B - a.B) * amount));

    public static bool HasReadableContrast(Color first, Color second) => ContrastRatio(first, second) >= 4.5;

    public static double ContrastRatio(Color first, Color second)
    {
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    // WCAG contrast: black text wins when (L + 0.05) / 0.05 >= 1.05 / (L + 0.05).
    public static Color ReadableTextOn(Color back) => Luminance(back) >= 0.179 ? Color.Black : Color.White;

    private static double Luminance(Color color)
    {
        static double Channel(int c) => c / 255.0 is var s && s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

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

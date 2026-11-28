namespace NeoSync.App;

/// <summary>
/// Classic Windows 2000 "Appearance" color schemes, recreated from
/// https://github.com/tomasz1986/classic2000 (public domain / Unlicense), which reproduces the
/// original named schemes' registry color values. "Default" means "don't override anything -
/// use normal system/WinForms colors."
/// </summary>
internal sealed class AppTheme
{
    public string Name { get; }
    public ClassicPalette? Palette { get; }

    /// <summary>The single color shown for this theme in swatches: its window/button face.</summary>
    public Color SwatchColor => Palette?.ButtonFace ?? SystemColors.Control;

    private AppTheme(string name, ClassicPalette? palette)
    {
        Name = name;
        Palette = palette;
    }

    public static readonly AppTheme Default = new("Default", null);
    public static readonly AppTheme Slate = new("Slate", ClassicPalette.Parse(
        "85 128 151", "136 184 216", "128 128 128", "160 188 200", "255 255 255", "192 192 192",
        "157 185 200", "85 128 151", "206 220 227", "0 0 0", "0 0 0",
        "157 185 200", "0 0 0", "85 128 151", "255 255 255", "157 185 200", "0 0 0", "85 128 151",
        "85 128 151", "255 255 255", "0 0 0", "85 128 151", "206 220 227") with { Desktop = Color.FromArgb(65, 65, 65) });
    public static readonly AppTheme Spruce = new("Spruce", ClassicPalette.Parse(
        "89 151 100", "152 200 232", "128 128 128", "168 204 176", "255 255 255", "208 227 211",
        "162 200 169", "89 151 100", "208 227 211", "0 0 0", "0 0 0",
        "162 200 169", "0 0 0", "89 151 100", "255 255 255", "162 200 169", "0 0 0", "89 151 100",
        "89 151 100", "255 255 255", "0 0 0", "89 151 100", "208 227 211") with { Desktop = Color.FromArgb(33, 63, 33) });
    public static readonly AppTheme Plum = new("Plum", ClassicPalette.Parse(
        "72 64 96", "160 132 184", "120 96 88", "168 152 120", "255 255 255", "168 152 144",
        "168 152 144", "120 96 88", "216 208 200", "0 0 0", "0 0 0",
        "168 152 144", "0 0 0", "0 128 128", "216 208 200", "168 152 144", "0 0 0", "0 128 128",
        "120 96 88", "213 204 200", "48 0 88", "72 64 96", "216 208 200") with { Desktop = Color.FromArgb(64, 40, 64) });
    public static readonly AppTheme Brick = new("Brick", ClassicPalette.Parse(
        "128 0 0", "176 116 64", "141 137 97", "200 184 112", "225 224 210", "225 224 210",
        "194 191 165", "141 137 97", "225 224 210", "0 0 0", "0 0 0",
        "194 191 165", "0 0 0", "141 137 97", "255 255 255", "194 191 165", "0 0 0", "141 137 97",
        "141 137 97", "225 224 210", "128 0 0", "128 0 0", "225 224 210") with { Desktop = Color.FromArgb(66, 0, 0) });
    public static readonly AppTheme Maple = new("Maple", ClassicPalette.Parse(
        "128 0 0", "192 156 56", "198 166 70", "224 200 136", "255 255 255", "242 236 215",
        "230 216 174", "198 166 70", "242 236 215", "0 0 0", "0 0 0",
        "230 216 174", "0 0 0", "198 166 70", "0 0 0", "230 216 174", "0 0 0", "198 166 70",
        "198 166 70", "255 255 255", "0 0 0", "198 166 70", "242 236 215"));
    public static readonly AppTheme Desert = new("Desert", ClassicPalette.Parse(
        "0 128 128", "132 189 170", "162 141 104", "232 208 128", "255 255 255", "255 255 255",
        "213 204 187", "162 141 104", "234 230 221", "0 0 0", "0 0 0",
        "213 204 187", "0 0 0", "0 128 128", "255 255 255", "213 204 187", "0 0 0", "0 128 128",
        "162 141 104", "255 255 255", "0 0 0", "0 128 128", "234 230 221") with { Desktop = Color.FromArgb(162, 141, 104) });
    public static readonly AppTheme Rose = new("Rose", ClassicPalette.Parse(
        "159 96 112", "216 204 208", "160 160 164", "208 212 208", "255 255 255", "125 125 125",
        "207 175 183", "159 96 112", "231 216 220", "0 0 0", "0 0 0",
        "207 175 183", "0 0 0", "159 96 112", "255 255 255", "207 175 183", "0 0 0", "159 96 112",
        "159 96 112", "255 255 255", "0 0 0", "159 96 112", "207 175 183"));
    public static readonly AppTheme RainyDay = new("Rainy Day", ClassicPalette.Parse(
        "79 101 125", "128 180 208", "128 128 128", "176 188 208", "255 255 255", "193 204 217",
        "131 153 177", "79 101 125", "193 204 217", "0 0 0", "0 0 0",
        "131 153 177", "0 0 0", "79 101 125", "255 255 255", "131 153 177", "0 0 0", "79 101 125",
        "79 101 125", "255 255 255", "0 0 0", "79 101 125", "193 204 217"));
    public static readonly AppTheme Teal = new("Teal", ClassicPalette.Parse(
        "0 128 128", "0 204 216", "128 128 128", "152 200 184", "255 255 255", "255 251 240",
        "192 192 192", "128 128 128", "255 255 255", "0 0 0", "0 0 0",
        "192 192 192", "0 0 0", "0 128 128", "255 255 255", "192 192 192", "0 0 0", "0 128 128",
        "128 128 128", "255 255 255", "0 0 0", "0 128 128", "192 192 192") with { Desktop = Color.FromArgb(0, 64, 64) });
    public static readonly AppTheme Lilac = new("Lilac", ClassicPalette.Parse(
        "90 78 177", "182 143 203", "128 128 128", "184 180 208", "255 255 255", "255 255 255",
        "174 168 217", "90 78 177", "216 213 236", "0 0 0", "0 0 0",
        "174 168 217", "0 0 0", "90 78 177", "255 255 255", "174 168 217", "0 0 0", "90 78 177",
        "90 78 177", "255 255 255", "0 0 0", "90 78 177", "174 168 217"));
    // Not one of the classic2000 schemes - a dark palette in the spirit of the High Contrast schemes.
    public static readonly AppTheme HighContrast = new("High Contrast", ClassicPalette.Parse(
        "0 122 204", "28 151 234", "62 62 66", "80 80 84", "255 255 255", "170 170 170",
        "45 45 48", "20 20 20", "62 62 66", "0 0 0", "220 220 220",
        "37 37 38", "220 220 220", "38 79 120", "255 255 255", "45 45 48", "220 220 220", "62 62 66",
        "150 150 150", "37 37 38", "220 220 220", "28 151 234", "30 30 30") with
    {
        ScrollThumb = Color.FromArgb(104, 104, 104)
    });

    // Picker order: white first, then rainbow order by each scheme's hue, then High Contrast.
    // Teal's window color is gray, so it's placed by its teal title/highlight color.
    public static readonly AppTheme[] All =
        [Default, Rose, Plum, Desert, Maple, Brick, Spruce, Teal, Slate, RainyDay, Lilac, HighContrast];

    public static AppTheme ByName(string? name) => Find(name) ?? Default;

    /// <summary>Looks up a saved theme name; "Dark Mode" is High Contrast's former name.</summary>
    public static AppTheme? Find(string? name) =>
        name == "Dark Mode" ? HighContrast : All.FirstOrDefault(t => t.Name == name);
}

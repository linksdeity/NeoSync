namespace NeoSync.App;

/// <summary>Theme label and solid-color swatch buttons (like a Paint color box), shared by the
/// Advanced menu, the preview editor, and the per-file theme popup.</summary>
internal sealed class ThemePicker : Control
{
    private const int SwatchSize = 33;
    private const int SwatchGap = 4;
    private const int LabelGap = 8;
    private const int LabelTopGap = 3;

    private readonly Label _label = new() { AutoSize = true, Text = "Theme", Margin = Padding.Empty };
    private readonly List<ThemeSwatch> _swatches = [];
    private readonly ToolTip _toolTip = new();
    private AppTheme? _selected = AppTheme.Default;
    private ClassicPalette? _palette;
    private bool _labelOnTop;

    public event Action<AppTheme>? ThemePicked;

    public ThemePicker()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = false;
        Controls.Add(_label);
        foreach (AppTheme theme in AppTheme.All)
        {
            var swatch = new ThemeSwatch(theme, this);
            swatch.Click += (_, _) => ThemePicked?.Invoke(theme);
            _toolTip.SetToolTip(swatch, theme.Name);
            _swatches.Add(swatch);
            Controls.Add(swatch);
        }
        LayoutPicker();
    }

    /// <summary>Centers the label above the swatches instead of to their left.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool LabelOnTop
    {
        get => _labelOnTop;
        set { _labelOnTop = value; LayoutPicker(); }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string LabelText
    {
        get => _label.Text;
        set { _label.Text = value; LayoutPicker(); }
    }

    public AppTheme? SelectedTheme => _selected;

    /// <summary>Colors the picker for <paramref name="theme"/> and marks it as selected.
    /// <paramref name="background"/> matches the surface it sits on, e.g. a menu.</summary>
    public void ApplyTheme(AppTheme theme, Color? background = null)
    {
        _palette = SystemInformation.HighContrast ? null : theme.Palette;
        BackColor = background ?? _palette?.Menu ?? SystemColors.Control;
        _label.BackColor = BackColor;
        _label.ForeColor = _palette?.MenuText ?? SystemColors.ControlText;
        ThemeManager.ApplyToolTip(_toolTip, theme);
        SetSelection(theme);
    }

    /// <summary>Marks a swatch as selected without recoloring; null selects none.</summary>
    public void SetSelection(AppTheme? theme)
    {
        _selected = theme;
        foreach (ThemeSwatch swatch in _swatches)
            swatch.Invalidate();
    }

    /// <summary>Draws a sunken Paint-style color box using the surrounding theme's bevel colors.</summary>
    public static void DrawSwatch(Graphics g, Rectangle r, Color color, ClassicPalette? chrome)
    {
        Color shadow = chrome?.ButtonShadow ?? SystemColors.ControlDark;
        Color dark = chrome?.ButtonDkShadow ?? SystemColors.ControlDarkDark;
        Color hilight = chrome?.ButtonHilight ?? SystemColors.ControlLightLight;
        Color face = chrome?.ButtonFace ?? SystemColors.Control;
        using (var fill = new SolidBrush(color)) g.FillRectangle(fill, r);
        void Bevel(Rectangle b, Color topLeft, Color bottomRight)
        {
            using var tl = new Pen(topLeft);
            using var br = new Pen(bottomRight);
            g.DrawLine(tl, b.Left, b.Bottom - 1, b.Left, b.Top);
            g.DrawLine(tl, b.Left, b.Top, b.Right - 1, b.Top);
            g.DrawLine(br, b.Right - 1, b.Top, b.Right - 1, b.Bottom - 1);
            g.DrawLine(br, b.Right - 1, b.Bottom - 1, b.Left, b.Bottom - 1);
        }
        Bevel(r, shadow, hilight);
        if (r.Width > 8 && r.Height > 8)
            Bevel(Rectangle.Inflate(r, -1, -1), dark, face);
    }

    private int SwatchRowWidth => _swatches.Count * SwatchSize + Math.Max(0, _swatches.Count - 1) * SwatchGap;

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size label = _label.GetPreferredSize(Size.Empty);
        return _labelOnTop
            ? new Size(Math.Max(label.Width, SwatchRowWidth), label.Height + LabelTopGap + SwatchSize)
            : new Size(label.Width + LabelGap + SwatchRowWidth, Math.Max(label.Height, SwatchSize));
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        LayoutPicker();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutPicker();
    }

    private void LayoutPicker()
    {
        Size preferred = GetPreferredSize(Size.Empty);
        if (Size != preferred) Size = preferred;
        int x, y;
        if (_labelOnTop)
        {
            _label.Location = new Point((Width - _label.Width) / 2, 0);
            x = (Width - SwatchRowWidth) / 2;
            y = _label.Bottom + LabelTopGap;
        }
        else
        {
            _label.Location = new Point(0, (Height - _label.Height) / 2);
            x = _label.Right + LabelGap;
            y = (Height - SwatchSize) / 2;
        }
        foreach (ThemeSwatch swatch in _swatches)
        {
            swatch.Bounds = new Rectangle(x, y, SwatchSize, SwatchSize);
            x += SwatchSize + SwatchGap;
        }
    }

    private sealed class ThemeSwatch : Control
    {
        private readonly AppTheme _theme;
        private readonly ThemePicker _owner;
        private bool _hover;

        public ThemeSwatch(AppTheme theme, ThemePicker owner)
        {
            _theme = theme;
            _owner = owner;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleName = $"{theme.Name} theme";
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Space or Keys.Enter || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Space or Keys.Enter)
            {
                OnClick(EventArgs.Empty);
                e.Handled = true;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = ClientRectangle;
            ClassicPalette? chrome = _owner._palette;
            using (var back = new SolidBrush(_owner.BackColor)) g.FillRectangle(back, r);
            DrawSwatch(g, Rectangle.Inflate(r, -2, -2), _theme.SwatchColor, chrome);

            Color? ring = _owner.SelectedTheme == _theme
                ? chrome is { } p && p.Menu.GetBrightness() < 0.25f ? p.MenuText : chrome?.ButtonDkShadow ?? SystemColors.ControlText
                : _hover ? chrome?.HotTrackingColor ?? SystemColors.HotTrack : null;
            if (ring is { } ringColor)
            {
                using var pen = new Pen(ringColor, 2) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
                g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, -4, -4));
        }
    }
}
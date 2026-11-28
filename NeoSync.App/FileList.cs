using NeoSync.Core.Device;
using System.Drawing.Drawing2D;

namespace NeoSync.App;

internal sealed record FileListEntry(NeoApplet Applet, int? FileIndex, string Label, string Preview)
{
    public override string ToString() => Preview.Length == 0 ? Label : $"{Label}: {Preview}";
}

/// <summary>A flat file menu with applet headings and permanent two-line file sections.</summary>
internal sealed class FileList : ListBox
{
    private const int WsClipChildren = 0x02000000;
    private readonly Func<int, AppTheme?> _fileTheme;
    private readonly List<(FileListEntry Entry, Button Info, Button Open)> _buttons = [];
    private AppTheme _theme = AppTheme.Default;
    private ClassicPalette? _palette;
    private Font? _labelFont;
    private Font? _previewFont;

    public event Action<FileListEntry>? InfoRequested;
    public event Action<FileListEntry>? OpenRequested;

    public FileList(Func<int, AppTheme?> fileTheme)
    {
        _fileTheme = fileTheme;
        DrawMode = DrawMode.OwnerDrawVariable;
        IntegralHeight = false;
        HorizontalScrollbar = false;
        SetStyle(ControlStyles.ResizeRedraw, true);
        UpdateFonts();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.Style |= WsClipChildren;
            return parameters;
        }
    }

    public void ApplyTheme(AppTheme theme)
    {
        _theme = theme;
        _palette = SystemInformation.HighContrast ? null : theme.Palette;
        BackColor = _palette is { } palette
            ? ClassicPalette.Blend(palette.TextAreaBack, palette.TextAreaText, 0.10)
            : SystemColors.Control;
        ForeColor = _palette?.TextAreaText ?? SystemColors.WindowText;
        foreach (var (entry, info, open) in _buttons)
            ApplyButtonTheme(entry, info, open);
        Invalidate();
    }

    public void UpdateFileTheme(int fileIndex)
    {
        foreach (var (entry, info, open) in _buttons)
            if (entry.Applet.IsAlphaWord && entry.FileIndex == fileIndex)
            {
                ApplyButtonTheme(entry, info, open);
                int index = Items.IndexOf(entry);
                if (IsHandleCreated && index >= 0) Invalidate(GetItemRectangle(index));
            }
    }

    private AppTheme ThemeFor(FileListEntry entry) =>
        entry is { Applet.IsAlphaWord: true, FileIndex: int fileIndex }
            ? _fileTheme(fileIndex) ?? _theme
            : _theme;

    private void ApplyButtonTheme(FileListEntry entry, Button info, Button open)
    {
        AppTheme theme = ThemeFor(entry);
        ThemeManager.Apply(info, theme);
        ThemeManager.Apply(open, theme);
    }

    public void ClearFiles()
    {
        foreach (var (_, info, open) in _buttons)
        {
            Controls.Remove(info);
            Controls.Remove(open);
            info.Dispose();
            open.Dispose();
        }
        _buttons.Clear();
        Items.Clear();
    }

    public void CreateFileButtons()
    {
        foreach (FileListEntry entry in Items)
        {
            if (entry.FileIndex is null) continue;
            Button info = CreateButton("Info", entry);
            Button open = CreateButton("Open", entry);
            info.Click += (_, _) => { SelectEntry(entry); InfoRequested?.Invoke(entry); };
            open.Click += (_, _) => { SelectEntry(entry); OpenRequested?.Invoke(entry); };
            _buttons.Add((entry, info, open));
            Controls.Add(info);
            Controls.Add(open);
        }
        PositionFileButtons();
    }

    private Button CreateButton(string text, FileListEntry entry)
    {
        var button = new Button
        {
            Text = text,
            AccessibleName = $"{text} {entry.Label}",
            Enabled = entry.Applet.IsAlphaWord,
            Visible = false
        };
        ThemeManager.Apply(button, ThemeFor(entry));
        button.GotFocus += (_, _) => InvalidateSelection();
        button.LostFocus += (_, _) => InvalidateSelection();
        return button;
    }

    private void SelectEntry(FileListEntry entry)
    {
        int index = Items.IndexOf(entry);
        if (index >= 0) SelectedIndex = index;
    }

    public Rectangle InfoButtonBounds(int index)
    {
        if (index < 0 || index >= Items.Count || Items[index] is not FileListEntry entry) return Rectangle.Empty;
        foreach (var (file, info, _) in _buttons)
            if (ReferenceEquals(file, entry)) return info.Bounds;
        return Rectangle.Empty;
    }

    private int ButtonWidth => Math.Max(LogicalToDeviceUnits(52),
        TextRenderer.MeasureText("Open", Font).Width + LogicalToDeviceUnits(16));

    private Rectangle CardBounds(Rectangle row) => row.IsEmpty ? Rectangle.Empty
        : Rectangle.Inflate(row, -LogicalToDeviceUnits(4), -LogicalToDeviceUnits(4));

    private GraphicsPath CreateEntryPath(Rectangle bounds, bool header)
    {
        var path = new GraphicsPath();
        if (header) path.AddRectangle(bounds);
        else
        {
            int radius = Math.Min(LogicalToDeviceUnits(6), Math.Min(bounds.Width, bounds.Height) / 2);
            path.AddRoundedRectangle(bounds, new Size(radius, radius));
        }
        return path;
    }

    public int EntryIndexFromPoint(Point location)
    {
        int index = IndexFromPoint(location);
        if (index < 0 || index >= Items.Count || Items[index] is not FileListEntry entry) return -1;
        if (entry.FileIndex is null) return index;
        Rectangle card = CardBounds(GetItemRectangle(index));
        if (card.Width <= 0 || card.Height <= 0) return -1;
        using var path = CreateEntryPath(card, false);
        return path.IsVisible(location) ? index : -1;
    }

    private void PositionFileButtons()
    {
        if (!IsHandleCreated) return;
        int padding = LogicalToDeviceUnits(6);
        int gap = LogicalToDeviceUnits(4);
        int width = ButtonWidth;
        int height = Font.Height + LogicalToDeviceUnits(8);
        foreach (var (entry, info, open) in _buttons)
        {
            int index = Items.IndexOf(entry);
            if (index < 0)
            {
                info.Visible = open.Visible = false;
                continue;
            }
            Rectangle row = GetItemRectangle(index);
            Rectangle card = CardBounds(row);
            int y = card.Top + (card.Height - height) / 2;
            int right = card.Right - padding;
            open.Bounds = new Rectangle(right - width, y, width, height);
            info.Bounds = new Rectangle(right - width * 2 - gap, y, width, height);
            bool visible = card.Width > 0 && card.Height > 0 && info.Top >= 0 && info.Bottom <= ClientSize.Height;
            info.Visible = open.Visible = visible;
        }
    }

    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        base.OnMeasureItem(e);
        // An empty native list can request measurement with the "no item" ID 0xFFFF.
        bool header = e.Index >= 0 && e.Index < Items.Count
            && Items[e.Index] is FileListEntry { FileIndex: null };
        e.ItemHeight = Font.Height * (header ? 1 : 2) + LogicalToDeviceUnits(header ? 12 : 20);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return;
        // Native owner-draw callbacks can use a screen DC, bypassing WinForms double buffering.
        using BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(e.Graphics, e.Bounds);
        DrawEntry(new DrawItemEventArgs(buffer.Graphics, e.Font, e.Bounds, e.Index, e.State,
            e.ForeColor, e.BackColor));
        buffer.Render(e.Graphics);
    }

    private void DrawEntry(DrawItemEventArgs e)
    {
        base.OnDrawItem(e);
        if (e.Index < 0 || e.Index >= Items.Count || Items[e.Index] is not FileListEntry entry)
        {
            using var background = new SolidBrush(BackColor);
            e.Graphics.FillRectangle(background, e.Bounds);
            return;
        }

        bool header = entry.FileIndex is null;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        ClassicPalette? palette = header ? _palette
            : SystemInformation.HighContrast ? null : ThemeFor(entry).Palette;
        Color back = header ? palette?.ButtonFace ?? SystemColors.Control : palette?.TextAreaBack ?? SystemColors.Window;
        Color fore = header ? palette?.ButtonText ?? SystemColors.ControlText : palette?.TextAreaText ?? SystemColors.WindowText;
        using (var background = new SolidBrush(BackColor)) e.Graphics.FillRectangle(background, e.Bounds);
        Rectangle bounds = header ? e.Bounds : CardBounds(e.Bounds);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        int padding = LogicalToDeviceUnits(6);
        int markerWidth = LogicalToDeviceUnits(5);
        int arrowWidth = LogicalToDeviceUnits(5);
        using var path = CreateEntryPath(bounds, header);
        GraphicsState state = e.Graphics.Save();
        try
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(back)) e.Graphics.FillPath(brush, path);
            e.Graphics.SetClip(path, CombineMode.Intersect);
            if (selected)
            {
                Color marker = ContainsFocus ? palette?.Hilight ?? SystemColors.Highlight
                    : palette?.ButtonShadow ?? SystemColors.ControlDark;
                int x = bounds.Left + markerWidth;
                int y = bounds.Top + bounds.Height / 2;
                int halfHeight = Math.Min(LogicalToDeviceUnits(6), bounds.Height / 2);
                Point[] arrow = [new(x, y - halfHeight), new(x + arrowWidth, y), new(x, y + halfHeight)];
                using (var brush = new SolidBrush(marker))
                {
                    e.Graphics.FillRectangle(brush, bounds.Left, bounds.Top, markerWidth, bounds.Height);
                    e.Graphics.FillPolygon(brush, arrow);
                }
                if (ClassicPalette.ContrastRatio(marker, back) < 3)
                {
                    using var outline = new Pen(ClassicPalette.ReadableTextOn(back));
                    e.Graphics.DrawLine(outline, x, bounds.Top, x, arrow[0].Y);
                    e.Graphics.DrawLines(outline, arrow);
                    e.Graphics.DrawLine(outline, x, arrow[2].Y, x, bounds.Bottom - 1);
                }
            }
        }
        finally { e.Graphics.Restore(state); }

        int buttonSpace = header ? 0 : ButtonWidth * 2 + LogicalToDeviceUnits(4);
        int textLeft = markerWidth + arrowWidth + padding;
        int textWidth = bounds.Width - textLeft - padding - buttonSpace - (header ? 0 : padding);
        var labelBounds = new Rectangle(bounds.Left + textLeft, bounds.Top + padding,
            Math.Max(0, textWidth), Font.Height);
        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter
            | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
            | TextFormatFlags.PreserveGraphicsTranslateTransform | TextFormatFlags.PreserveGraphicsClipping;
        TextRenderer.DrawText(e.Graphics, entry.Label, _labelFont ?? Font, labelBounds, fore, flags);
        if (!header)
        {
            var previewBounds = labelBounds with { Y = labelBounds.Bottom };
            Color previewColor = palette?.TextAreaGrayText ?? SystemColors.GrayText;
            if (palette is not null && !ClassicPalette.HasReadableContrast(back, previewColor))
                previewColor = fore;
            TextRenderer.DrawText(e.Graphics, entry.Preview, _previewFont ?? Font, previewBounds, previewColor, flags);
        }
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateFonts();
        if (IsHandleCreated)
        {
            RefreshItems();
            PositionFileButtons();
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RefreshItems();
        PositionFileButtons();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        PositionFileButtons();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0014)
        {
            // Rows paint their own background into a buffer; erase only the space below them.
            int top = Items.Count == 0 ? 0 : ClientSize.Height;
            if (Items.Count > 0)
            {
                Rectangle last = GetItemRectangle(Items.Count - 1);
                if (!last.IsEmpty) top = Math.Clamp(last.Bottom, 0, ClientSize.Height);
            }
            if (top < ClientSize.Height)
            {
                using var graphics = Graphics.FromHdc(m.WParam);
                using var brush = new SolidBrush(BackColor);
                graphics.FillRectangle(brush, 0, top, ClientSize.Width, ClientSize.Height - top);
            }
            m.Result = (IntPtr)1;
            return;
        }
        if (m.Msg is 0x0201 or 0x0203)
        {
            long coordinates = m.LParam.ToInt64();
            var location = new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16)));
            if (IndexFromPoint(location) >= 0 && EntryIndexFromPoint(location) < 0) return;
        }
        base.WndProc(ref m);
        // Native list scrolling can occur through the scrollbar, wheel, keyboard, or TopIndex.
        if (m.Msg is 0x0115 or 0x020A or 0x0100 or 0x0197)
            PositionFileButtons();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateSelection();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateSelection();
    }

    private void InvalidateSelection()
    {
        if (IsHandleCreated && SelectedIndex >= 0)
            Invalidate(GetItemRectangle(SelectedIndex));
    }

    private void UpdateFonts()
    {
        _labelFont?.Dispose();
        _previewFont?.Dispose();
        _labelFont = new Font(Font, Font.Style | FontStyle.Bold);
        _previewFont = new Font(Font, Font.Style | FontStyle.Italic);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _labelFont?.Dispose();
            _previewFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}

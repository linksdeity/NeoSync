using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NeoSync.App;

/// <summary>Shows the file list at its full height and scrolls it smoothly by pixels.</summary>
// A native list box can only scroll whole rows, so the list never scrolls itself; this panel
// moves it instead. The scrollbar matches the preview editor's: a flat track, a flat thumb, and
// triangle arrows in the theme's scrollbar colors.
internal sealed class FileListView : Panel
{
    private enum ScrollPart { None, LineUp, PageUp, Thumb, PageDown, LineDown }

    private const double AnimationMilliseconds = 150;

    private readonly FileList _list;
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 10 };
    private readonly System.Windows.Forms.Timer _repeat = new();
    private readonly Stopwatch _clock = new();
    private Color _trackColor = SystemColors.ControlLight;
    private Color _thumbColor = SystemColors.ControlDark;
    private int _contentHeight;
    private bool _scrollVisible;
    private double _offset;
    private double _animationFrom;
    private int _target;
    private ScrollPart _pressed;
    private Point _pointer;
    private int _thumbGrab;
    private int _wheelRemainder;

    public FileListView(FileList list)
    {
        _list = list;
        BorderStyle = BorderStyle.Fixed3D;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        list.Dock = DockStyle.None;
        list.Anchor = AnchorStyles.None;
        list.BorderStyle = BorderStyle.None;
        Controls.Add(list);
        list.ContentChanged += (_, _) => UpdateLayout();
        list.WheelScrolled += ScrollWheel;
        list.SelectedIndexChanged += (_, _) => EnsureVisible(list.SelectedIndex);
        list.EntryFocused += EnsureVisible;
        _animation.Tick += (_, _) => Animate();
        _repeat.Tick += (_, _) =>
        {
            _repeat.Interval = 50;
            if (_pressed is not (ScrollPart.None or ScrollPart.Thumb) && PartAt(_pointer, _target) == _pressed)
                Step(_pressed);
        };
    }

    /// <summary>The scroll position in pixels; setting it jumps without animating.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int ScrollOffset
    {
        get => _target;
        set
        {
            UpdateLayout();
            ScrollTo(value, animate: false);
        }
    }

    public void ApplyTheme(AppTheme theme)
    {
        _list.ApplyTheme(theme);
        ClassicPalette? palette = SystemInformation.HighContrast ? null : theme.Palette;
        _trackColor = palette?.Scrollbar ?? SystemColors.ControlLight;
        _thumbColor = palette?.ScrollThumb ?? SystemColors.ControlDark;
        BackColor = _list.BackColor;
        Invalidate();
    }

    private int MaxOffset => Math.Max(0, _contentHeight - ClientSize.Height);

    private int ScrollBarWidth => _scrollVisible ? SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi) : 0;

    private Rectangle ScrollBarBounds => _scrollVisible
        ? new Rectangle(ClientSize.Width - ScrollBarWidth, 0, ScrollBarWidth, ClientSize.Height)
        : Rectangle.Empty;

    private int PageStep => Math.Max(_list.ScrollLine, ClientSize.Height - _list.ScrollLine);

    private static bool AnimationsEnabled =>
        !SystemParametersInfo(0x1042, 0, out bool enabled, 0) || enabled; // SPI_GETCLIENTAREAANIMATION

    private void UpdateLayout()
    {
        _contentHeight = _list.ContentHeight;
        bool visible = ClientSize.Height > 0 && _contentHeight > ClientSize.Height;
        if (visible != _scrollVisible)
        {
            _scrollVisible = visible;
            if (!visible) EndPress();
        }
        _list.PageHeight = ClientSize.Height;
        _target = Math.Clamp(_target, 0, MaxOffset);
        _offset = Math.Clamp(_offset, 0, MaxOffset);
        if (!_animation.Enabled) _offset = _target;
        PlaceList();
        Invalidate();
    }

    private void PlaceList()
    {
        var bounds = new Rectangle(0, -(int)Math.Round(_offset),
            Math.Max(0, ClientSize.Width - ScrollBarWidth), Math.Max(_contentHeight, ClientSize.Height));
        if (_list.Bounds != bounds) _list.Bounds = bounds;
    }

    private void ScrollTo(int target, bool animate)
    {
        target = Math.Clamp(target, 0, MaxOffset);
        _target = target;
        if (animate && AnimationsEnabled && Math.Abs(target - _offset) >= 1)
        {
            // Retargeting mid-animation continues from the current position.
            _animationFrom = _offset;
            _clock.Restart();
            _animation.Start();
            return;
        }
        _animation.Stop();
        _offset = target;
        ShowOffset();
    }

    private void Animate()
    {
        double progress = Math.Min(1, _clock.Elapsed.TotalMilliseconds / AnimationMilliseconds);
        double eased = 1 - Math.Pow(1 - progress, 3);
        _offset = _animationFrom + (_target - _animationFrom) * eased;
        if (progress >= 1)
        {
            _offset = _target;
            _animation.Stop();
        }
        ShowOffset();
    }

    private void ShowOffset()
    {
        PlaceList();
        if (_scrollVisible) Invalidate(ScrollBarBounds);
        // Paint each frame now so the list and the thumb move together.
        _list.Update();
        Update();
    }

    private void EnsureVisible(int index)
    {
        if (index < 0 || index >= _list.Items.Count || !_list.IsHandleCreated) return;
        UpdateLayout();
        // Keep a file's applet heading in view along with its first file.
        int top = _list.ItemTop(_list.IsHeader(index - 1) ? index - 1 : index);
        int bottom = _list.ItemTop(index + 1);
        if (top < _target) ScrollTo(top, true);
        else if (bottom > _target + ClientSize.Height) ScrollTo(Math.Min(top, bottom - ClientSize.Height), true);
    }

    private void ScrollWheel(int delta)
    {
        if (!_scrollVisible) return;
        int lines = SystemInformation.MouseWheelScrollLines;
        int notch = lines < 0 ? PageStep : lines * _list.ScrollLine;
        // Precision touchpads send fractions of a notch; keep the remainder for the next one.
        _wheelRemainder += delta * notch;
        int pixels = _wheelRemainder / 120;
        _wheelRemainder -= pixels * 120;
        if (pixels != 0) ScrollTo(_target - pixels, true);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        ScrollWheel(e.Delta);
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        UpdateLayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateLayout();
    }

    private (Rectangle Up, Rectangle Track, Rectangle Thumb, Rectangle Down) ScrollLayout(double offset)
    {
        Rectangle bar = ScrollBarBounds;
        int arrow = Math.Min(LogicalToDeviceUnits(16), bar.Height / 2);
        var up = bar with { Height = arrow };
        var down = new Rectangle(bar.X, bar.Bottom - arrow, bar.Width, arrow);
        var track = Rectangle.FromLTRB(bar.X, up.Bottom, bar.Right, down.Top);
        int max = MaxOffset;
        if (track.Height <= 0 || _contentHeight <= 0 || max <= 0) return (up, track, Rectangle.Empty, down);
        int thumbHeight = Math.Clamp((int)((long)track.Height * bar.Height / _contentHeight),
            Math.Min(LogicalToDeviceUnits(16), track.Height), track.Height);
        int y = track.Top + (int)Math.Round((track.Height - thumbHeight) * Math.Clamp(offset, 0, max) / max);
        return (up, track, new Rectangle(bar.X, y, bar.Width, thumbHeight), down);
    }

    private ScrollPart PartAt(Point point, double offset)
    {
        if (!_scrollVisible || !ScrollBarBounds.Contains(point)) return ScrollPart.None;
        var (up, track, thumb, down) = ScrollLayout(offset);
        if (up.Contains(point)) return ScrollPart.LineUp;
        if (down.Contains(point)) return ScrollPart.LineDown;
        if (!track.Contains(point) || thumb.IsEmpty) return ScrollPart.None;
        if (point.Y < thumb.Top) return ScrollPart.PageUp;
        return point.Y >= thumb.Bottom ? ScrollPart.PageDown : ScrollPart.Thumb;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        ScrollPart part = PartAt(e.Location, _offset);
        if (part == ScrollPart.None) return;
        _pressed = part;
        _pointer = e.Location;
        if (part == ScrollPart.Thumb)
        {
            ScrollTo((int)Math.Round(_offset), animate: false);
            _thumbGrab = e.Y - ScrollLayout(_offset).Thumb.Top;
            return;
        }
        Step(part);
        _repeat.Interval = 350;
        _repeat.Start();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressed == ScrollPart.None) return;
        _pointer = e.Location;
        if (_pressed == ScrollPart.Thumb) DragThumb();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        EndPress();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) EndPress();
    }

    private void EndPress()
    {
        _pressed = ScrollPart.None;
        _repeat.Stop();
    }

    private void Step(ScrollPart part)
    {
        switch (part)
        {
            case ScrollPart.LineUp: ScrollTo(_target - _list.ScrollLine, true); break;
            case ScrollPart.LineDown: ScrollTo(_target + _list.ScrollLine, true); break;
            case ScrollPart.PageUp: ScrollTo(_target - PageStep, true); break;
            case ScrollPart.PageDown: ScrollTo(_target + PageStep, true); break;
        }
    }

    private void DragThumb()
    {
        var (_, track, thumb, _) = ScrollLayout(_offset);
        int travel = track.Height - thumb.Height;
        if (thumb.IsEmpty || travel <= 0) return;
        double fraction = Math.Clamp((double)(_pointer.Y - _thumbGrab - track.Top) / travel, 0, 1);
        ScrollTo((int)Math.Round(fraction * MaxOffset), animate: false);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_scrollVisible) return;
        Rectangle bar = ScrollBarBounds;
        var (up, _, thumb, down) = ScrollLayout(_offset);
        using (var track = new SolidBrush(_trackColor)) e.Graphics.FillRectangle(track, bar);
        using var thumbBrush = new SolidBrush(_thumbColor);
        if (!thumb.IsEmpty) e.Graphics.FillRectangle(thumbBrush, thumb);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        DrawArrow(e.Graphics, thumbBrush, up, true);
        DrawArrow(e.Graphics, thumbBrush, down, false);
    }

    private void DrawArrow(Graphics graphics, Brush brush, Rectangle bounds, bool up)
    {
        if (bounds.Height <= 0) return;
        float width = LogicalToDeviceUnits(8);
        float height = LogicalToDeviceUnits(4);
        float x = bounds.Left + (bounds.Width - width) / 2f;
        float y = bounds.Top + (bounds.Height - height) / 2f;
        PointF[] points = up
            ? [new(x, y + height), new(x + width / 2, y), new(x + width, y + height)]
            : [new(x, y), new(x + width / 2, y + height), new(x + width, y)];
        graphics.FillPolygon(brush, points);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animation.Dispose();
            _repeat.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);
}

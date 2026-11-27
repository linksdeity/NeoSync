using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Color = System.Drawing.Color;
using DataFormats = System.Windows.DataFormats;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using WpfControl = System.Windows.Controls.Control;
using WpfScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfColor = System.Windows.Media.Color;

namespace NeoSync.App;

internal sealed record EditorRoleColors(
    Color Selection, Color LineNumber, Color Divider, Color Stripe,
    Color TipBackground, Color TipText, Color TipBorder);

/// <summary>
/// Editable, wrapped plain text hosted in WinForms. All members must be used on the UI thread.
/// Text and selection offsets use UTF-16 indices. Assigned and pasted LF/CRLF text is normalized
/// like the preview form; standalone CR characters are retained.
/// </summary>
internal sealed class PreviewEditor : Forms.UserControl
{
    private readonly ElementHost _host;
    private readonly WpfTextBox _editor;
    private readonly EditorBackground _background;
    private readonly InputLanguageManager _inputLanguages;
    private readonly List<int> _logicalLineStarts = [0];
    private bool _showLineNumbers;
    private bool _showStripes;
    private Color _backgroundColor = System.Drawing.SystemColors.Window;
    private Color _textColor = System.Drawing.SystemColors.WindowText;
    private Color _trackColor = System.Drawing.SystemColors.ControlLight;
    private Color _thumbColor = System.Drawing.SystemColors.ControlDark;
    private EditorRoleColors? _roles;
    private int _gutterDigits = -1;
    private double _gutterFontSize;
    private ControlTemplate? _scrollBarTemplate;
    private bool _disposed;
    private readonly System.Windows.Controls.ToolTip _wordTip;
    private readonly System.Windows.Threading.DispatcherTimer _wordTipTimer;
    private bool _overUncheckedWord;
    private System.Windows.Controls.ContextMenu? _uncheckedWordMenu;

    public PreviewEditor()
    {
        SetStyle(Forms.ControlStyles.ContainerControl, true);
        TabStop = true;
        _editor = new WpfTextBox
        {
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 10 * 96.0 / 72.0,
            SpellCheck = { IsEnabled = true }
        };
        _inputLanguages = InputLanguageManager.Current;
        UpdateLanguage();
        _inputLanguages.InputLanguageChanged += InputLanguageChanged;

        _background = new EditorBackground(this, _editor) { IsHitTestVisible = false };
        var root = new Grid { ClipToBounds = true };
        root.Children.Add(_background);
        root.Children.Add(_editor);
        _host = new ElementHost { Dock = Forms.DockStyle.Fill, Child = root, TabStop = true };
        Controls.Add(_host);

        _editor.TextChanged += EditorTextChanged;
        System.Windows.DataObject.AddPastingHandler(_editor, EditorPasting);
        _editor.SizeChanged += EditorSizeChanged;
        _editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(EditorScrolled));
        _editor.LayoutUpdated += EditorLayoutUpdated;
        _editor.MouseMove += EditorMouseMove;
        _editor.MouseLeave += EditorMouseLeave;
        _editor.PreviewKeyDown += EditorPreviewKeyDown;
        _editor.PreviewMouseRightButtonUp += EditorPreviewMouseRightButtonUp;
        _wordTip = new System.Windows.Controls.ToolTip
        {
            Content = UncheckedWordTip,
            PlacementTarget = _editor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse
        };
        _wordTipTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _wordTipTimer.Tick += WordTipTimerTick;
        SystemParameters.StaticPropertyChanged += SystemParametersChanged;
        ApplyEffectiveColors();
    }

    /// <summary>
    /// Gets or replaces plain text. LF and CRLF are normalized in the same way as the existing
    /// preview form; assigning text raises <see cref="DocumentTextChanged"/> when it changes.
    /// Undo history for edits and assignments follows the WPF textbox's behavior.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string DocumentText
    {
        get => _editor.Text;
        set => _editor.Text = NormalizeLineEndings(value ?? string.Empty);
    }

    /// <summary>Raised after a user edit or a changed <see cref="DocumentText"/> assignment.</summary>
    public event EventHandler? DocumentTextChanged;

    /// <summary>Start of the selection in UTF-16 code units within <see cref="DocumentText"/>.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectionStart
    {
        get => _editor.SelectionStart;
        set => _editor.SelectionStart = value;
    }

    /// <summary>Selection length in UTF-16 code units within <see cref="DocumentText"/>.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectionLength
    {
        get => _editor.SelectionLength;
        set => _editor.SelectionLength = value;
    }

    /// <summary>Editor font size in typographic points; must be finite and greater than zero.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float EditorFontSizePoints
    {
        get => (float)(_editor.FontSize * 72.0 / 96.0);
        set
        {
            if (!float.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value));
            _editor.FontSize = value * 96.0 / 72.0;
            UpdateGutterWidth();
            _background.InvalidateVisual();
        }
    }

    /// <summary>Enables the native WPF spell checker, initially enabled.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SpellCheckEnabled
    {
        get => _editor.SpellCheck.IsEnabled;
        set
        {
            if (_editor.SpellCheck.IsEnabled == value) return;
            _editor.SpellCheck.IsEnabled = value;
            if (!value)
            {
                HideWordTip();
                // WPF leaves squiggles on lines it doesn't re-render; resetting the brush redraws them all.
                Brush foreground = _editor.Foreground;
                _editor.Foreground = Brushes.Transparent;
                _editor.Foreground = foreground;
            }
            _background.InvalidateVisual();
        }
    }

    /// <summary>Shows one number per logical line, only on that line's first visual row.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowLineNumbers
    {
        get => _showLineNumbers;
        set
        {
            if (_showLineNumbers == value) return;
            _showLineNumbers = value;
            UpdateGutterWidth();
            _background.InvalidateVisual();
        }
    }

    /// <summary>Alternates colors by logical line, including its wrapped rows; initially disabled.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowStripes
    {
        get => _showStripes;
        set
        {
            if (_showStripes == value) return;
            _showStripes = value;
            _background.InvalidateVisual();
        }
    }

    /// <summary>
    /// Applies opaque editor and scrollbar colors. Stripe and number colors use the role colors
    /// from <see cref="SetRoleColors"/> or are blended from the editor colors. System colors take
    /// precedence while Windows high contrast is enabled. Spelling suggestion colors remain system controlled.
    /// </summary>
    public void ApplyTheme(Color background, Color foreground, Color track, Color thumb)
    {
        _backgroundColor = background;
        _textColor = foreground;
        _trackColor = track;
        _thumbColor = thumb;
        ApplyEffectiveColors();
    }

    /// <summary>Optional classic color roles for the selection, line-number gutter, stripes, and
    /// unchecked-word tooltip; null derives them from the editor colors. Applied by the next
    /// <see cref="ApplyTheme"/> call.</summary>
    public void SetRoleColors(EditorRoleColors? roles) => _roles = roles;

    /// <summary>Moves keyboard focus into the editor; call after the control is visible.</summary>
    public bool FocusEditor() => _host.Focus() && _editor.Focus();

    // Windows' spell checker (ISpellChecker, which WPF uses) returns no result at all for words of
    // 64+ characters, so their spelling can't be established. They get a distinct dotted underline
    // and tooltip instead of a misspelling squiggle.
    private const int UncheckedWordLength = 64;
    private const string UncheckedWordTip =
        "Too long for Windows to spell-check (64 or more letters). This word was not checked.";
    private const string UncheckedWordMenuText = "Not spell-checked: 64+ letters";
    private static readonly System.Text.RegularExpressions.Regex LongWordPattern = new(
        @"[\p{L}\p{M}\p{Nd}'\u2019]{" + UncheckedWordLength + ",}",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static (int Start, int Length)? UncheckedWordSpan(string text, System.Text.RegularExpressions.Match match)
    {
        int start = match.Index, end = start + match.Length;
        while (start < end && text[start] is '\'' or '\u2019') start++;
        while (end > start && text[end - 1] is '\'' or '\u2019') end--;
        // Like the native checker, ALL-CAPS words and plain numbers are not spelling candidates.
        if (end - start < UncheckedWordLength) return null;
        for (int i = start; i < end; i++)
            if (char.IsLower(text[i])) return (start, end - start);
        return null;
    }

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c is '\'' or '\u2019' ||
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static bool IsInUncheckedWord(string text, int index)
    {
        if (index < 0 || index >= text.Length || !IsWordCharacter(text[index])) return false;
        int start = index, end = index + 1;
        while (start > 0 && IsWordCharacter(text[start - 1])) start--;
        while (end < text.Length && IsWordCharacter(text[end])) end++;
        var match = LongWordPattern.Match(text, start, end - start);
        return match.Success && UncheckedWordSpan(text, match) is (int s, int l) && index >= s && index < s + l;
    }

    private bool IsUncheckedWordAt(int index) =>
        _editor.SpellCheck.IsEnabled && IsInUncheckedWord(_editor.Text, index);

    // Setting TextBox.ToolTip while the pointer is already over the editor never opens it, so the
    // hint is opened directly once the pointer rests on an unchecked word.
    private void EditorMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        int index = _editor.GetCharacterIndexFromPoint(e.GetPosition(_editor), snapToText: false);
        bool over = IsUncheckedWordAt(index);
        if (over == _overUncheckedWord) return;
        if (over)
        {
            _overUncheckedWord = true;
            _wordTipTimer.Start();
        }
        else HideWordTip();
    }

    private void EditorMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => HideWordTip();

    private void WordTipTimerTick(object? sender, EventArgs e)
    {
        _wordTipTimer.Stop();
        if (_overUncheckedWord && _editor.IsMouseOver) _wordTip.IsOpen = true;
    }

    private void HideWordTip()
    {
        _overUncheckedWord = false;
        _wordTipTimer.Stop();
        _wordTip.IsOpen = false;
    }

    // WPF builds its default menu (with spelling suggestions) only when ContextMenu is unset, so a
    // custom menu is assigned just before opening, and only over an unchecked word.
    private void EditorPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        HideWordTip();
        PrepareContextMenu(IsUncheckedWordAt(
            _editor.GetCharacterIndexFromPoint(e.GetPosition(_editor), snapToText: false)));
    }

    private void EditorPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        HideWordTip();
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Shift))
        {
            int caret = _editor.CaretIndex;
            PrepareContextMenu(IsUncheckedWordAt(caret) || IsUncheckedWordAt(caret - 1));
        }
    }

    private void PrepareContextMenu(bool uncheckedWord)
    {
        if (uncheckedWord) _editor.ContextMenu = _uncheckedWordMenu ??= CreateUncheckedWordMenu();
        else _editor.ClearValue(FrameworkElement.ContextMenuProperty);
    }

    private System.Windows.Controls.ContextMenu CreateUncheckedWordMenu()
    {
        var menu = new System.Windows.Controls.ContextMenu();
        menu.Items.Add(new System.Windows.Controls.MenuItem
        {
            Header = UncheckedWordMenuText,
            IsEnabled = false
        });
        menu.Items.Add(new Separator());
        foreach (var (command, gesture) in new[]
        {
            (ApplicationCommands.Cut, "Ctrl+X"), (ApplicationCommands.Copy, "Ctrl+C"), (ApplicationCommands.Paste, "Ctrl+V")
        })
            menu.Items.Add(new System.Windows.Controls.MenuItem { Command = command, CommandTarget = _editor, InputGestureText = gesture });
        return menu;
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");

    private void EditorPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.FormatToApply != DataFormats.UnicodeText && e.FormatToApply != DataFormats.Text) return;
        if (e.DataObject.GetData(e.FormatToApply) is not string text) return;
        string normalized = NormalizeLineEndings(text);
        if (normalized == text) return;
        var data = new System.Windows.DataObject();
        data.SetData(DataFormats.UnicodeText, normalized);
        data.SetData(DataFormats.Text, normalized);
        e.DataObject = data;
    }

    private void EditorTextChanged(object sender, TextChangedEventArgs e)
    {
        RebuildLogicalLines();
        if (_showLineNumbers) UpdateGutterWidth();
        // The textbox hasn't laid out the new text yet, so redraw once its layout completes.
        _background.InvalidateAfterLayout();
        DocumentTextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildLogicalLines()
    {
        _logicalLineStarts.Clear();
        _logicalLineStarts.Add(0);
        string text = _editor.Text;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                _logicalLineStarts.Add(i + 1);
            }
            else if (text[i] == '\n')
            {
                _logicalLineStarts.Add(i + 1);
            }
        }
    }

    private void UpdateGutterWidth(bool force = false)
    {
        double width = 0;
        int digits = 0;
        if (_showLineNumbers)
        {
            int count = _logicalLineStarts.Count;
            do { digits++; count /= 10; } while (count != 0);
            if (!force && digits == _gutterDigits && _gutterFontSize == _editor.FontSize) return;
            var sample = _background.MakeText(new string('8', digits));
            width = Math.Ceiling(sample.WidthIncludingTrailingWhitespace) + EditorBackground.GutterPadding;
        }
        else if (!force && _gutterDigits == 0) return;
        _gutterDigits = digits;
        _gutterFontSize = _editor.FontSize;
        _editor.Margin = new Thickness(width, 0, 0, 0);
        _background.GutterWidth = width;
    }

    private void EditorSizeChanged(object sender, SizeChangedEventArgs e) => _background.InvalidateVisual();
    private void EditorScrolled(object sender, ScrollChangedEventArgs e) => _background.InvalidateVisual();
    private void EditorLayoutUpdated(object? sender, EventArgs e)
    {
        double viewportHeight = _editor.ViewportHeight;
        if (viewportHeight > 0)
        {
            // Auto repeatedly remeasures large wrapped documents; pin an already-needed scrollbar
            // until the content fits again.
            var visibility = _editor.ExtentHeight > viewportHeight
                ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
            if (_editor.VerticalScrollBarVisibility != visibility)
                _editor.VerticalScrollBarVisibility = visibility;
        }
        _background.InvalidateIfGeometryChanged();
    }

    private void InputLanguageChanged(object sender, InputLanguageEventArgs e) => UpdateLanguage();

    private void UpdateLanguage()
    {
        CultureInfo language = _inputLanguages.CurrentInputLanguage;
        _editor.Language = XmlLanguage.GetLanguage(language.IetfLanguageTag);
    }

    private void SystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SystemParameters.HighContrast))
            ApplyEffectiveColors();
    }

    private void ApplyEffectiveColors()
    {
        bool highContrast = SystemParameters.HighContrast;
        var background = highContrast ? System.Windows.SystemColors.WindowColor : ToWpfColor(_backgroundColor);
        var text = highContrast ? System.Windows.SystemColors.WindowTextColor : ToWpfColor(_textColor);
        var stripe = highContrast ? background
            : _roles is { } r ? Blend(background, ToWpfColor(r.Stripe), 0.55) : Blend(background, text, 0.08);
        var number = highContrast ? text : _roles is { } n ? ToWpfColor(n.LineNumber) : Blend(background, text, 0.55);
        var gutter = highContrast ? background
            : _roles is { } g ? Blend(background, ToWpfColor(g.Divider), 0.12) : Blend(background, text, 0.05);
        var divider = highContrast ? text : _roles is { } d ? ToWpfColor(d.Divider) : Blend(background, text, 0.2);
        _editor.Foreground = new SolidColorBrush(text);
        _editor.CaretBrush = _editor.Foreground;
        if (highContrast)
            _editor.Resources.Remove(typeof(WpfScrollBar));
        else
        {
            var scrollBarStyle = new Style(typeof(WpfScrollBar));
            scrollBarStyle.Setters.Add(new Setter(WpfControl.BackgroundProperty, new SolidColorBrush(ToWpfColor(_trackColor))));
            scrollBarStyle.Setters.Add(new Setter(WpfControl.ForegroundProperty, new SolidColorBrush(ToWpfColor(_thumbColor))));
            _scrollBarTemplate ??= (ControlTemplate)XamlReader.Parse(ScrollBarTemplateXaml);
            scrollBarStyle.Setters.Add(new Setter(WpfControl.TemplateProperty, _scrollBarTemplate));
            _editor.Resources[typeof(WpfScrollBar)] = scrollBarStyle;
        }
        _background.SetColors(background, stripe, number, gutter, divider);
        if (!highContrast && _roles is { } roles)
        {
            _editor.SelectionBrush = new SolidColorBrush(ToWpfColor(roles.Selection));
            _wordTip.Background = new SolidColorBrush(ToWpfColor(roles.TipBackground));
            _wordTip.Foreground = new SolidColorBrush(ToWpfColor(roles.TipText));
            _wordTip.BorderBrush = new SolidColorBrush(ToWpfColor(roles.TipBorder));
        }
        else
        {
            _editor.ClearValue(WpfTextBox.SelectionBrushProperty);
            _wordTip.ClearValue(WpfControl.BackgroundProperty);
            _wordTip.ClearValue(WpfControl.ForegroundProperty);
            _wordTip.ClearValue(WpfControl.BorderBrushProperty);
        }
    }

    private static WpfColor ToWpfColor(Color color) => WpfColor.FromRgb(color.R, color.G, color.B);
    private static WpfColor Blend(WpfColor a, WpfColor b, double amount) => WpfColor.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * amount),
        (byte)Math.Round(a.G + (b.G - a.G) * amount),
        (byte)Math.Round(a.B + (b.B - a.B) * amount));

    // This template uses ScrollBar's documented PART_Track and routed scroll commands;
    // in high contrast it is removed so WPF can use the system template instead.
    private const string ScrollBarTemplateXaml = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         TargetType="{x:Type ScrollBar}">
          <ControlTemplate.Resources>
            <Style x:Key="Arrow" TargetType="{x:Type RepeatButton}">
              <Setter Property="Focusable" Value="False"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="{x:Type RepeatButton}">
                    <Border Background="{TemplateBinding Background}">
                      <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Border>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            <Style x:Key="Page" TargetType="{x:Type RepeatButton}">
              <Setter Property="Focusable" Value="False"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="{x:Type RepeatButton}">
                    <Border Background="Transparent"/>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            <Style x:Key="Thumb" TargetType="{x:Type Thumb}">
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="{x:Type Thumb}">
                    <Border Background="{TemplateBinding Background}"/>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
          </ControlTemplate.Resources>
          <DockPanel Background="{TemplateBinding Background}">
            <RepeatButton DockPanel.Dock="Top" Height="16" Style="{StaticResource Arrow}"
                          Background="{TemplateBinding Background}" Command="ScrollBar.LineUpCommand">
              <Path Fill="{TemplateBinding Foreground}" Data="M 0 4 L 4 0 L 8 4 Z"/>
            </RepeatButton>
            <RepeatButton DockPanel.Dock="Bottom" Height="16" Style="{StaticResource Arrow}"
                          Background="{TemplateBinding Background}" Command="ScrollBar.LineDownCommand">
              <Path Fill="{TemplateBinding Foreground}" Data="M 0 0 L 4 4 L 8 0 Z"/>
            </RepeatButton>
            <Track x:Name="PART_Track" IsDirectionReversed="True"
                   Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}"
                   ViewportSize="{TemplateBinding ViewportSize}"
                   Value="{Binding Value, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
              <Track.DecreaseRepeatButton>
                <RepeatButton Style="{StaticResource Page}" Command="ScrollBar.PageUpCommand"/>
              </Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton>
                <RepeatButton Style="{StaticResource Page}" Command="ScrollBar.PageDownCommand"/>
              </Track.IncreaseRepeatButton>
              <Track.Thumb>
                <Thumb Background="{TemplateBinding Foreground}" Style="{StaticResource Thumb}"/>
              </Track.Thumb>
            </Track>
          </DockPanel>
        </ControlTemplate>
        """;

    protected override void OnEnter(EventArgs e)
    {
        base.OnEnter(e);
        if (!_disposed) FocusEditor();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
            _inputLanguages.InputLanguageChanged -= InputLanguageChanged;
            _editor.TextChanged -= EditorTextChanged;
            System.Windows.DataObject.RemovePastingHandler(_editor, EditorPasting);
            _editor.SizeChanged -= EditorSizeChanged;
            _editor.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(EditorScrolled));
            _editor.LayoutUpdated -= EditorLayoutUpdated;
            _editor.MouseMove -= EditorMouseMove;
            _editor.MouseLeave -= EditorMouseLeave;
            _editor.PreviewKeyDown -= EditorPreviewKeyDown;
            _editor.PreviewMouseRightButtonUp -= EditorPreviewMouseRightButtonUp;
            _wordTipTimer.Stop();
            _wordTipTimer.Tick -= WordTipTimerTick;
            _wordTip.IsOpen = false;
            Controls.Remove(_host);
            _host.Child = null;
            _host.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class EditorBackground(PreviewEditor owner, WpfTextBox editor) : FrameworkElement
    {
        private Brush _baseBrush = Brushes.White;
        private Brush _stripeBrush = Brushes.White;
        private Brush _numberBrush = Brushes.Black;
        private Brush _gutterBrush = Brushes.White;
        private Pen _dividerPen = new(Brushes.Gray, 1);
        // Numbers end NumberGap before the divider, which sits DividerGap before the text.
        private const double NumberGap = 5, DividerGap = 4;
        public const double GutterPadding = 4 + NumberGap + DividerGap;
        private const double NumberScale = 0.9;
        private double _lastWidth = double.NaN, _lastHeight, _lastOffset, _lastFontSize;
        private int _lastLineCount = -1;
        private bool _pendingLayout;
        private int _layoutRetries;
        public double GutterWidth { get; set; }

        public void InvalidateAfterLayout()
        {
            _pendingLayout = true;
            InvalidateVisual();
        }

        private void RetryWhenLayoutReady()
        {
            if (_layoutRetries++ >= 20) return;
            Dispatcher.BeginInvoke(InvalidateVisual, System.Windows.Threading.DispatcherPriority.Background);
        }

        public void SetColors(WpfColor background, WpfColor stripe, WpfColor number, WpfColor gutter, WpfColor divider)
        {
            _baseBrush = new SolidColorBrush(background);
            _gutterBrush = new SolidColorBrush(gutter);
            _dividerPen = new Pen(new SolidColorBrush(divider), 1);
            _dividerPen.Freeze();
            _stripeBrush = new SolidColorBrush(stripe);
            _numberBrush = new SolidColorBrush(number);
            _uncheckedPen = CreateUncheckedPen(_numberBrush);
            InvalidateVisual();
        }

        public FormattedText MakeText(string text) => new(
            text, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight, editor.FontStretch),
            editor.FontSize * NumberScale, _numberBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        public void InvalidateIfGeometryChanged()
        {
            if (_pendingLayout)
            {
                _pendingLayout = false;
                InvalidateVisual();
                return;
            }
            if (_lastWidth == editor.ActualWidth && _lastHeight == editor.ActualHeight &&
                _lastOffset == editor.VerticalOffset && _lastFontSize == editor.FontSize &&
                _lastLineCount == editor.LineCount) return;
            _lastWidth = editor.ActualWidth;
            _lastHeight = editor.ActualHeight;
            _lastOffset = editor.VerticalOffset;
            _lastFontSize = editor.FontSize;
            _lastLineCount = editor.LineCount;
            InvalidateVisual();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            owner.UpdateGutterWidth(force: true);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.DrawRectangle(_baseBrush, null, new Rect(RenderSize));
            double gutter = owner._showLineNumbers ? Math.Min(GutterWidth, RenderSize.Width) : 0;
            if (gutter > 0)
            {
                dc.DrawRectangle(_gutterBrush, null, new Rect(0, 0, gutter, RenderSize.Height));
                double x = Math.Round(gutter - DividerGap) + 0.5;
                dc.DrawLine(_dividerPen, new System.Windows.Point(x, 0), new System.Windows.Point(x, RenderSize.Height));
            }
            bool spelling = editor.SpellCheck.IsEnabled;
            if ((!owner._showStripes && !owner._showLineNumbers && !spelling) ||
                RenderSize.Width <= 0 || RenderSize.Height <= 0) return;

            // An empty document still has one line, so a count below one means layout is pending.
            int lineCount = editor.LineCount;
            int first = lineCount > 0 ? editor.GetFirstVisibleLineIndex() : -1;
            int last = lineCount > 0 ? Math.Min(editor.GetLastVisibleLineIndex(), lineCount - 1) : -1;
            if (first < 0 || last < first)
            {
                // Line metrics are unavailable while the textbox's layout is invalid.
                RetryWhenLayoutReady();
                return;
            }
            bool layoutPending = false;
            double bottom = 0, height = 0;
            int lastLogical = -1;
            for (int line = first; line <= last; line++)
            {
                int index = editor.GetCharacterIndexFromLineIndex(line);
                Rect rect = index < 0 ? Rect.Empty : editor.GetRectFromCharacterIndex(index);
                if (rect.IsEmpty || rect.Height <= 0)
                {
                    layoutPending = true;
                    continue;
                }
                height = rect.Height;
                bottom = rect.Bottom;
                int found = owner._logicalLineStarts.BinarySearch(index);
                int logical = found >= 0 ? found : ~found - 1;
                lastLogical = logical;
                if (owner._showStripes && (logical & 1) != 0)
                    dc.DrawRectangle(_stripeBrush, null, new Rect(gutter, rect.Top, RenderSize.Width - gutter, rect.Height));

                if (owner._showLineNumbers)
                {
                    if (found >= 0)
                    {
                        var number = MakeText((logical + 1).ToString(CultureInfo.CurrentCulture));
                        dc.DrawText(number, new System.Windows.Point(
                            GutterWidth - DividerGap - NumberGap - number.WidthIncludingTrailingWhitespace,
                            rect.Top + (rect.Height - number.Height) / 2));
                    }
                }
            }
            if (layoutPending) RetryWhenLayoutReady();
            else _layoutRetries = 0;
            if (owner._showStripes && height > 0)
            {
                for (int line = lastLogical + 1; bottom < RenderSize.Height; line++, bottom += height)
                    if ((line & 1) != 0)
                        dc.DrawRectangle(_stripeBrush, null, new Rect(gutter, bottom, RenderSize.Width - gutter, height));
            }
            if (spelling && !layoutPending) DrawUncheckedWordMarks(dc, first, last);
        }

        private Pen _uncheckedPen = CreateUncheckedPen(Brushes.Gray);

        private static Pen CreateUncheckedPen(Brush brush)
        {
            var pen = new Pen(brush, 1) { DashStyle = DashStyles.Dot };
            pen.Freeze();
            return pen;
        }

        private void DrawUncheckedWordMarks(DrawingContext dc, int firstLine, int lastLine)
        {
            string text = editor.Text;
            int from = editor.GetCharacterIndexFromLineIndex(firstLine);
            int to = editor.GetCharacterIndexFromLineIndex(lastLine) + editor.GetLineLength(lastLine);
            from = Math.Clamp(from, 0, text.Length);
            to = Math.Clamp(to, from, text.Length);
            // Include boundary words for length checks without drawing their off-screen rows.
            int scanFrom = from, scanTo = to;
            while (scanFrom > 0 && IsWordCharacter(text[scanFrom - 1])) scanFrom--;
            while (scanTo < text.Length && IsWordCharacter(text[scanTo])) scanTo++;

            for (var match = LongWordPattern.Match(text, scanFrom, scanTo - scanFrom); match.Success; match = match.NextMatch())
                if (UncheckedWordSpan(text, match) is (int start, int length))
                    DrawUnderlineRuns(dc, Math.Max(start, from), Math.Min(start + length, to));
        }

        // A long word can wrap across rows, so draw one underline per visible row it occupies.
        private void DrawUnderlineRuns(DrawingContext dc, int start, int end)
        {
            if (start >= end) return;
            int firstLine = editor.GetLineIndexFromCharacterIndex(start);
            int lastLine = editor.GetLineIndexFromCharacterIndex(end - 1);
            if (firstLine < 0 || lastLine < firstLine)
            {
                RetryWhenLayoutReady();
                return;
            }

            for (int line = firstLine; line <= lastLine; line++)
            {
                int lineStart = editor.GetCharacterIndexFromLineIndex(line);
                int lineLength = editor.GetLineLength(line);
                if (lineStart < 0 || lineLength < 0) { RetryWhenLayoutReady(); return; }
                int rowStart = Math.Max(start, lineStart);
                int rowEnd = Math.Min(end, lineStart + lineLength);
                if (rowStart >= rowEnd) continue;
                Rect left = editor.GetRectFromCharacterIndex(rowStart);
                Rect right = editor.GetRectFromCharacterIndex(rowEnd - 1, trailingEdge: true);
                if (left.IsEmpty || right.IsEmpty || Math.Abs(left.Top - right.Top) > 0.5)
                {
                    RetryWhenLayoutReady();
                    continue;
                }
                DrawUnderline(dc, new Rect(left.Left, left.Top, Math.Max(0, right.Left - left.Left), left.Height));
            }
        }

        private void DrawUnderline(DrawingContext dc, Rect run)
        {
            if (run.Width <= 0 || run.Bottom < 0) return;
            // Character rects are in the textbox's coordinates, which are offset by the line-number gutter.
            run.Offset((Vector)editor.TranslatePoint(new System.Windows.Point(0, 0), this));
            double y = Math.Round(run.Bottom - 1) + 0.5;
            dc.DrawLine(_uncheckedPen, new System.Windows.Point(run.Left, y), new System.Windows.Point(run.Right, y));
        }
    }
}

using System.Text;

namespace NeoSync.App;

/// <summary>Window showing a file's full decoded text - the tree only ever shows a short
/// first-words preview, this is for seeing (and now editing) everything.</summary>
internal sealed class FilePreviewForm : Form
{
    private readonly PreviewEditor _editor;
    private readonly Button _btnSave;
    private readonly Label _lblStatus;
    private readonly ThemePicker _themePicker;
    private readonly ToolTip _toolTip;
    private readonly Action<string, Action<bool, uint?>> _onSave;
    private uint? _fileSizeLimitBytes;
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 3500 };
    private AppTheme _appTheme;
    private float _fontSize = 10f;
    private bool _isDirty;
    private bool _isSaving;

    /// <summary>Raised when the user picks a theme for this file in the editor.</summary>
    public event Action<AppTheme>? ThemePicked;
    public event Action<FileEditorOptions>? EditorOptionsChanged;
    private bool _suppressTextChanged;
    private bool _hasStatusMessage;
    private bool _statusIsWarning;
    private int _currentContentSizeBytes;
    private int _wordCount;
    private string _originalText;
    private string _lastGoodText;

    public FilePreviewForm(string fileName, string text, AppTheme appTheme, Point ownerLocation,
        uint? fileSizeLimitBytes, Action<string> onDownload,
        Action<string, Action<bool, uint?>> onSave, FileEditorOptions? editorOptions = null)
    {
        editorOptions ??= new FileEditorOptions();
        if (!editorOptions.IsValid) throw new ArgumentOutOfRangeException(nameof(editorOptions));
        _fontSize = editorOptions.FontSize;
        _appTheme = appTheme;
        _fileSizeLimitBytes = fileSizeLimitBytes;
        _onSave = onSave;

        Text          = fileName;
        StartPosition = FormStartPosition.Manual;
        Font          = new Font("Segoe UI", 9f);
        // Same default size as the main window, offset diagonally so it doesn't sit directly
        // on top of it - the two can be seen and worked with side by side.
        Size          = new Size(760, 860);
        Location      = new Point(ownerLocation.X + 48, ownerLocation.Y + 48);
        MinimumSize   = new Size(380, 240);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        string normalizedText = text.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n");
        _originalText = normalizedText;
        _lastGoodText = normalizedText;
        MainForm.EncodeAlphaWordTextWithLength(normalizedText, out _currentContentSizeBytes);
        _wordCount = CountWords(normalizedText);

        _editor = new PreviewEditor
        {
            Dock = DockStyle.Fill,
            EditorFontSizePoints = _fontSize,
            SpellCheckEnabled = editorOptions.SpellCheck,
            ShowLineNumbers = editorOptions.Lines,
            ShowStripes = editorOptions.Stripes,
            DocumentText = normalizedText
        };
        _editor.DocumentTextChanged += TxtBody_TextChanged;

        var actionButtonSize = new Size(104, 34);
        var toolButtonSize = new Size(88, 34);

        _btnSave = new Button
        {
            Text = "Save", AutoSize = false, Size = actionButtonSize, TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0, 0, 16, 0), Enabled = false
        };
        _btnSave.Click += (_, _) => DoSave();

        var btnDownload = new Button
        {
            Text = "Download", AutoSize = false, Size = actionButtonSize,
            TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 0, 16, 0)
        };
        btnDownload.Click += (_, _) => onDownload(_editor.DocumentText);

        // "+"/"-" rather than arrows - this app already uses \u25b2/\u25bc-style arrows for the
        // Advanced dropdown and the slide-toggle control, where they mean something else entirely.
        var btnFontUp = new Button
        {
            Text = "A+", AutoSize = false, Size = new Size(52, 34), Padding = Padding.Empty,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(0, 0, 2, 0)
        };
        var btnFontDown = new Button
        {
            Text = "A-", AutoSize = false, Size = new Size(52, 34), Padding = Padding.Empty,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 8f), Margin = new Padding(0, 0, 16, 0)
        };
        btnFontUp.Click   += (_, _) => ChangeFontSize(+1);
        btnFontDown.Click += (_, _) => ChangeFontSize(-1);

        var tip = new ToolTip();
        _toolTip = tip;

        // Theme swatches act as the editor's color palette.
        _themePicker = new ThemePicker { Margin = new Padding(0) };
        _themePicker.ThemePicked += theme =>
        {
            ApplyTheme(theme);
            ThemePicked?.Invoke(theme);
        };

        var pnlToolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true, Padding = new Padding(8, 8, 8, 4)
        };
        pnlToolbar.Controls.AddRange([_btnSave, btnDownload, btnFontUp, btnFontDown]);

        CheckBox CreateOption(string text, bool initialState, string description, Action<bool> onChanged)
        {
            var button = new CheckBox
            {
                Text = text, Appearance = Appearance.Button, AutoSize = false, Size = toolButtonSize,
                TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 0, 2, 0),
                Checked = initialState, AccessibleName = description
            };
            tip.SetToolTip(button, description);
            button.CheckedChanged += (_, _) =>
            {
                onChanged(button.Checked);
                NotifyEditorOptionsChanged();
            };
            return button;
        }

        pnlToolbar.Controls.AddRange([
            CreateOption("Spelling", editorOptions.SpellCheck, "Toggle spell checking", value => _editor.SpellCheckEnabled = value),
            CreateOption("Lines", editorOptions.Lines, "Toggle line numbers", value => _editor.ShowLineNumbers = value),
            CreateOption("Stripes", editorOptions.Stripes, "Toggle zebra striping", value => _editor.ShowStripes = value)
        ]);

        var pnlPalette = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Padding = new Padding(8, 4, 8, 4)
        };
        pnlPalette.Controls.Add(_themePicker);
        // The palette row doesn't wrap, so never let the window get narrower than the swatches.
        MinimumSize = new Size(Math.Max(MinimumSize.Width,
            _themePicker.GetPreferredSize(Size.Empty).Width + pnlPalette.Padding.Horizontal + Width - ClientSize.Width),
            MinimumSize.Height);

        _lblStatus = new Label
        {
            Dock = DockStyle.Fill, Padding = new Padding(8, 0, 8, 0),
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
        };
        var pnlStatus = new Panel
        {
            Dock = DockStyle.Bottom, Height = 28
        };
        pnlStatus.Controls.Add(_lblStatus);

        var pnlBody = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.Fixed3D };
        pnlBody.Controls.Add(_editor);

        Controls.Add(pnlBody);
        Controls.Add(pnlToolbar);
        Controls.Add(pnlPalette);
        Controls.Add(pnlStatus);

        _statusTimer.Tick += (_, _) => ShowStatus(string.Empty, isWarning: false);
        FormClosed += (_, _) => _statusTimer.Dispose();
        FormClosing += FilePreviewForm_FormClosing;
        Activated += (_, _) => RefreshChromeAfterActivation();
        Deactivate += (_, _) => RefreshChromeAfterActivation();
        Shown += (_, _) =>
        {
            _editor.SelectionStart = 0;
            _editor.SelectionLength = 0;
            UpdateCounter();
        };

        ApplyTheme(_appTheme);
    }

    private void FilePreviewForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_isDirty) return;

        DialogResult result = MessageBox.Show(this,
            "You have unsaved changes. Close without saving?",
            "NeoSync - Unsaved Changes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (result != DialogResult.Yes) e.Cancel = true;
    }

    /// <summary>Strips characters the Neo can't represent and enforces the device's available
    /// RAM, both live as the user types or pastes - simpler and more foolproof than letting
    /// unsupported input in and highlighting it after the fact.</summary>
    private void TxtBody_TextChanged(object? sender, EventArgs e)
    {
        if (_suppressTextChanged) return;

        string text = _editor.DocumentText;
        string filtered = FilterAndMeasure(text, out int contentBytes, out int wordCount);
        bool hadIllegalChars = filtered.Length != text.Length;

        bool exceedsLimit = _fileSizeLimitBytes is uint limit &&
            Math.Max(contentBytes, MainForm.AlphaWordMinimumFileBytes) > limit;
        if (exceedsLimit && contentBytes > _currentContentSizeBytes)
        {
            ShowStatus("Not enough space for this edit.", isWarning: true, temporary: true);
            SetTextPreservingCursor(_lastGoodText);
            return;
        }

        _currentContentSizeBytes = contentBytes;
        _wordCount = wordCount;
        _lastGoodText = filtered;
        _isDirty = filtered != _originalText;
        _btnSave.Enabled = _isDirty && !_isSaving;

        if (hadIllegalChars)
        {
            SetTextPreservingCursor(filtered);
            ShowStatus("Removed character(s) the Neo can't display.", isWarning: true, temporary: true);
        }
        else if (exceedsLimit)
            ShowStatus("Reduce this file before saving; it exceeds the current save limit.", isWarning: true, temporary: true);
        else if (!_isSaving)
            ShowStatus(string.Empty, isWarning: false);
    }

    private static string FilterAndMeasure(string text, out int contentBytes, out int wordCount)
    {
        StringBuilder? filtered = null;
        contentBytes = 0;
        wordCount = 0;
        bool inWord = false;
        char previous = '\0';
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!NeoCharacterSet.TryEncode(c, out _, out bool escape))
            {
                if (filtered is null)
                {
                    filtered = new StringBuilder(text.Length);
                    filtered.Append(text, 0, i);
                }
                continue;
            }

            filtered?.Append(c);
            // CRLF becomes one Neo paragraph byte.
            if (c != '\n' || previous != '\r') contentBytes += escape ? 3 : 1;
            if (char.IsWhiteSpace(c)) inWord = false;
            else if (!inWord) { wordCount++; inWord = true; }
            previous = c;
        }
        return filtered?.ToString() ?? text;
    }

    private static int CountWords(string text)
    {
        int count = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c)) inWord = false;
            else if (!inWord) { count++; inWord = true; }
        }
        return count;
    }

    private void SetTextPreservingCursor(string newText)
    {
        int cursor = Math.Min(_editor.SelectionStart, newText.Length);
        _suppressTextChanged = true;
        _editor.DocumentText = newText;
        _editor.SelectionStart = cursor;
        _editor.SelectionLength = 0;
        _suppressTextChanged = false;
    }

    private void DoSave()
    {
        if (_isSaving) return;
        _isSaving = true;
        _btnSave.Enabled = false;
        ShowStatus("Saving\u2026", isWarning: false);
        string savedText = _editor.DocumentText;
        _onSave(savedText, (success, fileSizeLimit) =>
        {
            if (IsDisposed) return;
            _isSaving = false;
            _fileSizeLimitBytes = fileSizeLimit;
            if (success)
            {
                _originalText = savedText;
                _isDirty = _editor.DocumentText != _originalText;
                _btnSave.Enabled = _isDirty;
                ShowStatus("Saved.", isWarning: false, temporary: true);
            }
            else
            {
                _btnSave.Enabled = _isDirty;
                ShowStatus("Save failed.", isWarning: true, temporary: true);
            }
        });
    }

    /// <summary>Free RAM is shared by every file, so another window's save changes this file's limit.</summary>
    public void UpdateFileSizeLimit(uint? fileSizeLimit)
    {
        if (_isSaving) return; // the save's own completion sets the limit
        _fileSizeLimitBytes = fileSizeLimit;
        if (!_hasStatusMessage) UpdateCounter();
    }

    private void ShowStatus(string message, bool isWarning, bool temporary = false)
    {
        _statusTimer.Stop();
        if (string.IsNullOrEmpty(message))
        {
            _hasStatusMessage = false;
            _statusIsWarning = false;
            _lblStatus.ForeColor = StatusTextColor;
            UpdateCounter();
            return;
        }

        _hasStatusMessage = true;
        _statusIsWarning = isWarning;
        _lblStatus.ForeColor = SystemInformation.HighContrast
            ? SystemColors.WindowText
            : isWarning ? Color.Firebrick : StatusTextColor;
        _lblStatus.Text = message;
        if (temporary) _statusTimer.Start();
    }

    private void UpdateCounter()
    {
        string storage;
        if (_fileSizeLimitBytes is not uint limit)
            storage = "File limit unavailable";
        else if (limit < MainForm.AlphaWordMinimumFileBytes)
            storage = "No space to save this file";
        else
        {
            double percent = Math.Floor(_currentContentSizeBytes * 10000.0 / limit) / 100;
            long remaining = Math.Max(0, (long)limit - _currentContentSizeBytes);
            storage = $"{percent:0.00}% of file limit  |  {remaining:N0} B left";
        }
        _lblStatus.Text = $"{_wordCount:N0} words  |  {storage}";
    }

    private void ChangeFontSize(int delta)
    {
        float size = Math.Clamp(_fontSize + delta, FileEditorOptions.MinimumFontSize, FileEditorOptions.MaximumFontSize);
        if (size == _fontSize) return;
        _fontSize = size;
        _editor.EditorFontSizePoints = _fontSize;
        NotifyEditorOptionsChanged();
    }

    private void NotifyEditorOptionsChanged() => EditorOptionsChanged?.Invoke(new FileEditorOptions(
        _fontSize, _editor.SpellCheckEnabled, _editor.ShowLineNumbers, _editor.ShowStripes));

    /// <summary>Called by the main window when the file's theme, or the main theme it follows, changes.</summary>
    public void ApplyTheme(AppTheme theme)
    {
        _appTheme = theme;
        ThemeManager.Apply(this, theme, excludedControls: [_editor]);
        ThemeManager.ApplyToolTip(_toolTip, theme);
        // "Default" has no override colors, so fall back to system colors.
        bool highContrast = SystemInformation.HighContrast;
        ClassicPalette? palette = highContrast ? null : theme.Palette;
        Color back = palette?.TextAreaBack ?? SystemColors.Window;
        Color text = palette?.TextAreaText ?? SystemColors.WindowText;
        // A desktop-colored editor can be dark, so derive its stripes and gutter from its own
        // text color instead of the scheme's light bevel colors.
        bool desktop = palette?.Desktop is not null;
        _editor.SetRoleColors(palette is null ? null : new EditorRoleColors(
            palette.Hilight,
            desktop ? palette.TextAreaGrayText : palette.GrayText,
            desktop ? ClassicPalette.Blend(back, text, 0.35) : palette.ButtonShadow,
            desktop ? ClassicPalette.Blend(back, text, 0.18) : palette.ButtonHilight,
            palette.InfoWindow, palette.InfoText, palette.ButtonDkShadow));
        _editor.ApplyTheme(
            back,
            text,
            palette?.Scrollbar ?? SystemColors.ControlLight,
            palette?.ScrollThumb ?? SystemColors.ControlDark);
        _lblStatus.ForeColor = highContrast
            ? SystemColors.WindowText
            : _statusIsWarning ? Color.Firebrick : (palette?.ButtonText ?? SystemColors.ControlText);
        if (!_hasStatusMessage) UpdateCounter();
        FormChromeTheme.Apply(this, theme);
    }

    private Color StatusTextColor => _appTheme.Palette?.ButtonText ?? SystemColors.ControlText;

    // Activation events fire before Windows finishes switching the active window.
    private void RefreshChromeAfterActivation()
    {
        if (IsHandleCreated) BeginInvoke(() => FormChromeTheme.Apply(this, _appTheme));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FormChromeTheme.Apply(this, _appTheme);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is 0x001A or 0x031A)
            ApplyTheme(_appTheme);
    }

}

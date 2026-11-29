using NeoSync.Core.Device;
using NeoSync.Core.Ipc;
using NeoSync.Core.Protocol;
using NeoSync.Core.Usb;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NeoSync.App;

internal sealed partial class MainForm : Form
{
    private const uint NeoWriteReserveBytes = 1024;
    private const int MaxFileReadBytes = 0xFFFFFF;
    internal const int AlphaWordMinimumFileBytes = 512;
    private INeoDevice? _device;
    private List<NeoApplet> _applets = [];
    private uint _usageUsedBytes;
    private uint _usageFreeBytes;
    private uint _flashFreeBytes;
    private bool _usageHasData;
    private AppTheme _currentTheme = AppTheme.Default;
    private readonly FileThemeSettings _fileThemes = new(FileThemeSettings.DefaultPath);
    private readonly FileEditorSettings _fileEditorSettings = new(FileEditorSettings.DefaultPath);
    private readonly FileNameSettings _fileNames = new(FileNameSettings.DefaultPath);
    private bool _fileNameReadErrorReported;
    private readonly Dictionary<int, FileInfoSummary> _fileInfo = new();
    // One preview window per file; the main window stays usable while they're open.
    private readonly Dictionary<int, (FilePreviewForm Form, NeoApplet Applet)> _openPreviews = new();
    private readonly HashSet<int> _previewsLoading = new();
    private bool _busy;
    private bool _minimumSizeUpdatePending;
    private float _busyPosition;
    private readonly System.Windows.Forms.Timer _busyTimer = new() { Interval = 30 };

    // Created on the UI thread so its hidden message-only window shares the form's message
    // pump - ConnectAsync (a background thread) awaits its Tasks, which is thread-safe.
    private readonly DeviceArrivalWatcher _deviceWatcher = new();

    public MainForm()
    {
        InitializeComponent();
        ApplyTheme(ThemeSettings.GetTheme());
        Activated += (_, _) => RefreshChromeAfterActivation();
        Deactivate += (_, _) => RefreshChromeAfterActivation();
        menuAdvanced.Closed += (_, _) => RefreshChromeAfterActivation();
        _busyTimer.Tick += (_, _) =>
        {
            _busyPosition += 0.03f;
            if (_busyPosition > 1.3f) _busyPosition = -0.3f;
            pnlUsageBar.Invalidate();
        };
    }

    private void ApplyTheme(AppTheme theme)
    {
        _currentTheme = theme;
        // Select first: theming the menu recolors its hosted picker but keeps the selection.
        themeSwatches.SetSelection(theme);
        ThemeManager.Apply(this, theme, menuAdvanced, btnConnect);
        ThemeManager.ApplyToolTip(lblStatusTip, theme);
        pnlUsageBar.Invalidate();
        FormChromeTheme.Apply(this, theme);
        // Previews of files on Default follow the main theme live.
        foreach (var (fileIndex, (form, _)) in _openPreviews)
            if (_fileThemes.Get(FileSettingsKey(fileIndex)) is null) form.ApplyTheme(theme);
    }

    // Activation events fire before Windows finishes switching the active window.
    private void RefreshChromeAfterActivation()
    {
        if (IsHandleCreated) BeginInvoke(() => FormChromeTheme.Apply(this, _currentTheme));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        FormChromeTheme.Apply(this, _currentTheme);
        QueueMinimumSizeUpdate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        QueueMinimumSizeUpdate();
    }

    private void QueueMinimumSizeUpdate()
    {
        if (!IsHandleCreated || _minimumSizeUpdatePending) return;
        _minimumSizeUpdatePending = true;
        // Changing MinimumSize during layout can leave child bounds at the old window size.
        BeginInvoke(() =>
        {
            _minimumSizeUpdatePending = false;
            UpdateMinimumSize();
        });
    }

    private void UpdateMinimumSize()
    {
        if (pnlButtons is null || fileListView is null || tableLayout is null || statusStrip is null) return;
        Size toolbar = pnlButtons.GetPreferredSize(Size.Empty);
        int width = toolbar.Width + pnlButtons.Margin.Horizontal + tableLayout.Padding.Horizontal
            + LogicalToDeviceUnits(12);
        int height = toolbar.Height + pnlButtons.Margin.Vertical
            + (int)Math.Ceiling(tableLayout.RowStyles[1].Height)
            + fileList.MinimumViewportHeight + fileListView.Height - fileListView.ClientSize.Height
            + fileListView.Margin.Vertical + tableLayout.Padding.Vertical + statusStrip.Height;
        Size minimum = SizeFromClientSize(new Size(width, height));
        if (MinimumSize != minimum) MinimumSize = minimum;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is 0x001A or 0x031A)
            ApplyTheme(_currentTheme);
    }

    // ── Button handlers ───────────────────────────────────────────────────────

    private void btnConnect_Click(object sender, EventArgs e)
    {
        if (!CloseAllPreviews()) return;
        if (_device != null)
        {
            // Connected → disconnect and reboot Neo to keyboard mode
            INeoDevice deviceToClose = _device;
            _device = null;
            Text = BaseTitle;
            _applets.Clear();
            fileList.ClearFiles();
            btnConnect.Enabled   = false;
            btnDownload.Enabled  = false;
            btnUpload.Enabled    = false;
            btnDelete.Enabled    = false;
            btnQuickSync.PrimaryEnabled = false;
            btnConnect.Text      = "Connect";
            HideUsageBar();
            SetStatus("Disconnecting\u2026", busy: true);

            // Restart() blocks on device I/O - run it off the UI thread. A stuck BD04 after
            // this reboot is already handled by Connect's own driver recovery (it force-installs
            // WinUSB whenever BD04 isn't healthy), so there's nothing else to poll for here.
            Task.Run(() =>
            {
                deviceToClose.Restart();
                deviceToClose.Dispose();
            }).ContinueWith(_ =>
            {
                Invoke(() => { SetStatus("Disconnected."); btnConnect.Enabled = true; });
            });
            return;
        }

        // Disconnected → start connecting
        SetStatus("Connecting\u2026", busy: true);
        btnConnect.Enabled   = false;
        btnDownload.Enabled  = false;
        btnUpload.Enabled    = false;
        btnDelete.Enabled    = false;
        btnQuickSync.PrimaryEnabled = false;
        fileList.ClearFiles();
        _applets.Clear();
        _device?.Dispose();
        _device = null;
        HideUsageBar();

        Task.Run(ConnectAsync).ContinueWith(t =>
        {
            if (t.Exception != null)
                Invoke(() => SetStatus($"Error: {t.Exception.InnerException?.Message ?? t.Exception.Message}"));
        }, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Connects to a file-backed stand-in Neo so files can be browsed and edited
    /// without hardware. Disconnect works the same as for a real device.</summary>
    private void ConnectVirtualNeo()
    {
        if (_device != null || !btnConnect.Enabled) return;

        VirtualNeoDevice device;
        try { device = new VirtualNeoDevice(VirtualNeoDevice.DefaultFolder); }
        catch (Exception ex)
        {
            SetStatus($"Could not start Virtual Neo: {ex.Message}");
            return;
        }

        fileList.ClearFiles();
        _device  = device;
        _applets = device.EnumerateApplets();
        Text     = $"{BaseTitle} - Virtual Neo";
        PopulateFileList(_applets, device.GetAvailableRam(), device.GetAvailableRom());
        SetStatus($"Connected to Virtual Neo ({device.Folder}).");
    }

    private void btnDownload_Click(object sender, EventArgs e)
    {
        if (_device is null) return;
        if (fileList.SelectedItem is not FileListEntry { FileIndex: int fileIndex } entry) return;
        NeoApplet applet = entry.Applet;

        NeoFileAttributes? attr = _device.GetFileAttributes(applet, fileIndex);

        // Local labels and size suffixes are only for display, not download filenames.
        string? realName = attr?.FileName;
        string defaultName = !string.IsNullOrEmpty(realName) ? realName
            : _fileInfo.TryGetValue(fileIndex, out FileInfoSummary? info) ? info.Name : $"File {fileIndex}";

        PromptAndDownloadFile(applet, fileIndex, defaultName,
            onStarted:  () => btnDownload.Enabled = false,
            onComplete: () => btnDownload.Enabled = IsAlphaWordFileSelected());
    }

    /// <summary>Shared Save-As-and-download flow used by both the main Download button and the
    /// file preview window's Download button.</summary>
    private void PromptAndDownloadFile(NeoApplet applet, int fileIndex, string suggestedName,
        Action? onStarted = null, Action? onComplete = null)
    {
        using var dlg = new SaveFileDialog
        {
            Title      = "Save file from Neo",
            Filter     = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            DefaultExt = "txt",
            FileName   = suggestedName
        };

        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        SetStatus("Downloading…");
        onStarted?.Invoke();

        Task.Run(() => DownloadFile(applet, fileIndex, dlg.FileName))
            .ContinueWith(_ => Invoke(() => onComplete?.Invoke()));
    }

    private void btnUpload_Click(object sender, EventArgs e)
    {
        if (_device is null) return;
        if (fileList.SelectedItem is not FileListEntry { FileIndex: int fileIndex } entry) return;
        NeoApplet applet = entry.Applet;
        if (!EnsureNoPreviewOpen(fileIndex, "upload over")) return;

        using var dlg = new OpenFileDialog
        {
            Title  = "Upload file to Neo",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog() != DialogResult.OK) return;

        SetStatus("Uploading…");
        btnUpload.Enabled = false;

        Task.Run(() => UploadFile(applet, fileIndex, dlg.FileName))
            .ContinueWith(_ => Invoke(() =>
            {
                btnUpload.Enabled = IsAlphaWordFileSelected();
            }));
    }

    private void btnDelete_Click(object sender, EventArgs e)
    {
        if (_device is null) return;
        if (fileList.SelectedItem is not FileListEntry { FileIndex: int fileIndex } entry) return;
        NeoApplet applet = entry.Applet;
        if (!EnsureNoPreviewOpen(fileIndex, "delete")) return;

        string? preview = GetSelectedFilePreviewText();
        string previewLine = string.IsNullOrEmpty(preview) ? "(no preview available)" : preview;

        var confirm = MessageBox.Show(this,
            $"Delete file {fileIndex} on the Neo?\r\n\r\nPreview: {previewLine}\r\n\r\nThis cannot be undone.",
            "NeoSync - Delete File", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (confirm != DialogResult.Yes) return;

        SetStatus("Deleting…");
        btnDelete.Enabled = false;

        Task.Run(() => DeleteFile(applet, fileIndex))
            .ContinueWith(_ => Invoke(() =>
            {
                btnDelete.Enabled = IsAlphaWordFileSelected();
            }));
    }

    /// <summary>Returns the preview text already shown in the list for the selected file,
    /// without a fresh device read.</summary>
    private string? GetSelectedFilePreviewText()
    {
        return (fileList.SelectedItem as FileListEntry)?.Preview;
    }

    private void fileList_SelectedIndexChanged(object? sender, EventArgs e)
    {
        bool fileSelected = IsAlphaWordFileSelected();
        btnDownload.Enabled = fileSelected;
        btnUpload.Enabled   = fileSelected;
        btnDelete.Enabled   = fileSelected;
    }

    /// <summary>Double-clicking a file (or its preview line) shows the full decoded text -
    /// the file section only ever shows the first few words.</summary>
    private void fileList_MouseDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        int index = fileList.EntryIndexFromPoint(e.Location);
        if (index < 0 || fileList.Items[index] is not FileListEntry { Applet.IsAlphaWord: true, FileIndex: int fileIndex } entry) return;
        OpenPreview(entry.Applet, fileIndex);
    }

    /// <summary>Opens a file in its own preview editor, or brings its existing one to the front.</summary>
    private void OpenPreview(NeoApplet applet, int fileIndex)
    {
        if (_openPreviews.TryGetValue(fileIndex, out var open))
        {
            if (open.Form.WindowState == FormWindowState.Minimized) open.Form.WindowState = FormWindowState.Normal;
            open.Form.Activate();
            return;
        }
        if (_device is null || !_previewsLoading.Add(fileIndex)) return;

        INeoDevice device = _device;
        NeoFileAttributes? selectedAttributes = device.GetFileAttributes(applet, fileIndex);
        if (selectedAttributes is null)
        {
            _previewsLoading.Remove(fileIndex);
            SetStatus("Could not read the file's attributes; preview not opened.");
            return;
        }
        string fileName = selectedAttributes.FileName is { Length: > 0 } name
            ? name : $"File {fileIndex}";

        SetStatus("Loading preview\u2026", busy: true);
        Task.Run(() =>
        {
            byte[]? data = ReadFullFile(device, applet, fileIndex, selectedAttributes);
            if (data is not { Length: > 0 }) return (Text: (string?)null, Limit: (uint?)null);
            try
            {
                return (Text: ConvertAlphaWordBytes(data), Limit: GetFileSizeLimit(device, applet, fileIndex));
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }).ContinueWith(t => Invoke(() =>
        {
            _previewsLoading.Remove(fileIndex);
            if (!t.IsCompletedSuccessfully)
            {
                SetStatus($"Could not load preview: {t.Exception?.GetBaseException().Message ?? "operation cancelled"}.");
                return;
            }
            if (t.Result.Text is not { } text)
            {
                SetStatus("Could not read the complete file; preview not opened.");
                return;
            }
            if (_device != device)
            {
                SetStatus("The Neo was disconnected; preview not opened.");
                return;
            }

            SetStatus("Ready.");
            string key = FileSettingsKey(fileIndex);
            // Cascade each new window so several previews don't stack exactly on top of each other.
            int cascade = LogicalToDeviceUnits(28) * (_openPreviews.Count % 8);
            var preview = new FilePreviewForm(FileDisplayName(fileIndex, fileName), text, _fileThemes.Get(key) ?? _currentTheme,
                new Point(Location.X + cascade, Location.Y + cascade), t.Result.Limit,
                onDownload: previewText => DownloadPreviewText(fileName, previewText),
                onSave: (newText, onComplete) => SaveEditedFile(applet, fileIndex, newText, onComplete),
                editorOptions: _fileEditorSettings.Get(key));
            preview.EditorOptionsChanged += options => _fileEditorSettings.Set(key, options);
            preview.ThemePicked += picked =>
            {
                // Picking the main theme for a file that already follows it changes nothing.
                if (_fileThemes.Get(key) is null && picked == _currentTheme) return;
                _fileThemes.Set(key, picked);
                fileList.UpdateFileTheme(fileIndex);
            };
            preview.FormClosed += (_, _) => _openPreviews.Remove(fileIndex);
            _openPreviews[fileIndex] = (preview, applet);
            preview.Show(this);
        }));
    }

    /// <summary>Closes every preview editor (each asks about unsaved changes). Returns false
    /// if the user kept any of them open.</summary>
    private bool CloseAllPreviews()
    {
        foreach (var (form, _) in _openPreviews.Values.ToList()) form.Close();
        return _openPreviews.Count == 0;
    }

    /// <summary>Upload and Delete replace a file's contents, which would leave an open preview
    /// editing (and later saving over) text that no longer exists on the Neo.</summary>
    private bool EnsureNoPreviewOpen(int fileIndex, string action)
    {
        if (!_openPreviews.TryGetValue(fileIndex, out var open)) return true;
        MessageBox.Show(this, $"File {fileIndex} is open in a preview editor. Close it before you {action} this file.",
            "NeoSync - File Open", MessageBoxButtons.OK, MessageBoxIcon.Information);
        open.Form.Activate();
        return false;
    }

    /// <summary>After any write, free RAM changes for every file, so open previews get fresh limits.</summary>
    private void RefreshPreviewLimits(INeoDevice device, uint availRam)
    {
        foreach (var (fileIndex, (form, applet)) in _openPreviews)
            form.UpdateFileSizeLimit(GetFileSizeLimit(device, applet, fileIndex, availRam));
    }
    /// <summary>Writes the preview window's current text straight to disk - a plain Save-As,
    /// no device round-trip needed since it's just saving what's already shown on screen
    /// (which may include unsaved edits).</summary>
    private void DownloadPreviewText(string suggestedName, string text)
    {
        using var dlg = new SaveFileDialog
        {
            Title      = "Save file from Neo",
            Filter     = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            DefaultExt = "txt",
            FileName   = suggestedName
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            File.WriteAllText(dlg.FileName, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            SetStatus($"Saved to {dlg.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not save file:\r\n{ex.Message}",
                "NeoSync - Download", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Writes the preview window's edited text back to the device. The window already
    /// filters unsupported characters and enforces available RAM live as the user types, so
    /// the RAM check here is a final guard rather than the primary defense.</summary>
    private void SaveEditedFile(NeoApplet applet, int fileIndex, string text, Action<bool, uint?> onComplete)
    {
        SetStatus("Saving\u2026", busy: true);
        INeoDevice? device = _device;
        if (device is null)
        {
            SetStatus("Save failed: no Neo connected.");
            onComplete(false, null);
            return;
        }

        byte[] data = EncodeAlphaWordText(text);
        uint? fileSizeLimit = GetFileSizeLimit(device, applet, fileIndex);
        if (fileSizeLimit is uint limit && data.Length > limit)
        {
            SetStatus($"Save cancelled: encoded size {data.Length:N0} B exceeds the file limit of {limit:N0} B.");
            CryptographicOperations.ZeroMemory(data);
            onComplete(false, limit);
            return;
        }

        Task.Run(() =>
        {
            try { return device.WriteFile(applet, fileIndex, data); }
            finally { CryptographicOperations.ZeroMemory(data); }
        }).ContinueWith(t => Invoke(() =>
        {
            if (!t.IsCompletedSuccessfully)
            {
                SetStatus($"Save failed: {t.Exception?.GetBaseException().Message ?? "operation cancelled"}.");
                onComplete(false, fileSizeLimit);
                return;
            }

            bool ok = t.Result;
            SetStatus(ok ? "Saved." : "Save failed.");
            uint? refreshedLimit = fileSizeLimit;
            uint? availRamForOthers = null;
            if (ok)
            {
                uint availRamAfter = device.GetAvailableRam();
                uint availRomAfter = device.GetAvailableRom();
                refreshedLimit = GetFileSizeLimit(device, applet, fileIndex, availRamAfter);
                availRamForOthers = availRamAfter;
                PopulateFileList(_applets, availRamAfter, availRomAfter);
            }
            onComplete(ok, refreshedLimit);
            if (availRamForOthers is uint ram) RefreshPreviewLimits(device, ram);
        }));
    }

    /// <summary>Download, Upload, and Delete only apply to AlphaWord files.</summary>
    private bool IsAlphaWordFileSelected()
        => fileList.SelectedItem is FileListEntry { Applet.IsAlphaWord: true, FileIndex: not null };

    private void btnQuickSync_Click(object sender, EventArgs e)
    {
        if (_device is null) return;

        SetStatus("Quick Sync starting…", busy: true);
        btnQuickSync.PrimaryEnabled = false;

        Task.Run(QuickSync).ContinueWith(t =>
        {
            Invoke(() =>
            {
                btnQuickSync.PrimaryEnabled = _device is not null;
                if (t.Exception != null)
                {
                    string message = t.Exception.InnerException?.Message ?? t.Exception.Message;
                    SetStatus($"Quick Sync failed: {message}");
                    MessageBox.Show(this, $"Quick Sync failed:\r\n{message}",
                        "NeoSync - Quick Sync", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            });
        });
    }

    private bool IsVirtualNeoConnected => _device is VirtualNeoDevice;

    private void OpenQuickSyncFolder()
    {
        string folder = QuickSyncSettings.GetFolder(IsVirtualNeoConnected);
        Directory.CreateDirectory(folder);
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Couldn't open the folder:\r\n{ex.Message}",
                "NeoSync - Open Quick Sync Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ChangeQuickSyncFolder()
    {
        bool virtualNeo = IsVirtualNeoConnected;
        using var dlg = new FolderBrowserDialog
        {
            Description         = virtualNeo
                ? "Choose the folder Quick Sync should save Virtual Neo files to"
                : "Choose the folder Quick Sync should save files to",
            SelectedPath        = QuickSyncSettings.GetFolder(virtualNeo),
            ShowNewFolderButton = true
        };

        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        QuickSyncSettings.SetFolder(virtualNeo, dlg.SelectedPath);
        MessageBox.Show(this, $"Quick Sync will now save to:\r\n{dlg.SelectedPath}",
            "NeoSync - Quick Sync", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>
    /// Backs up whatever's currently in the Quick Sync folder into a timestamped Archive
    /// subfolder, then downloads every non-empty AlphaWord file into it fresh.
    /// </summary>
    private void QuickSync()
    {
        string folder = QuickSyncSettings.GetFolder(IsVirtualNeoConnected);
        Directory.CreateDirectory(folder);

        string[] existing = Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly);
        if (existing.Length > 0)
        {
            string archiveDir = Path.Combine(folder, "Archive", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
            Directory.CreateDirectory(archiveDir);
            foreach (string file in existing)
                File.Move(file, Path.Combine(archiveDir, Path.GetFileName(file)), overwrite: true);
            // busy: true -- SetStatus defaults to false, which would otherwise hide the
            // marquee for the rest of the sync (the actual download loop below never
            // updates the status again until it's done).
            Invoke(() => SetStatus($"Backed up {existing.Length} existing file(s)…", busy: true));
        }

        NeoApplet? alphaWord = _applets.FirstOrDefault(a => a.IsAlphaWord);
        if (alphaWord is null)
        {
            Invoke(() =>
            {
                SetStatus("Quick Sync: no AlphaWord files found.");
                MessageBox.Show(this, "No AlphaWord files were found on the Neo.",
                    "NeoSync - Quick Sync", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
            return;
        }

        int fileCount = alphaWord.FileCount > 0
            ? alphaWord.FileCount
            : (_device?.GetAppletFileCount(alphaWord) ?? 0);

        int synced = 0;
        int failed = 0;
        for (int i = 1; i <= fileCount; i++)
        {
            NeoFileAttributes? attr = _device?.GetFileAttributes(alphaWord, i);
            if (attr is null || _device is null)
            {
                failed++;
                continue;
            }

            byte[]? data = ReadFullFile(_device, alphaWord, i, attr);
            if (data is null || data.Length == 0)
            {
                failed++;
                continue;
            }

            try
            {
                string text = ConvertAlphaWordBytes(data);
                // A short upload pads to the same 512-byte minimum block as MinSize itself, so
                // AllocSize can't reliably flag "empty" -- skip based on decoded content instead.
                if (string.IsNullOrWhiteSpace(text)) continue;

                string baseName = string.IsNullOrEmpty(attr.FileName) ? $"File {i}" : attr.FileName;
                string destPath = Path.Combine(folder, SanitizeFileName(baseName) + ".txt");
                File.WriteAllText(destPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                synced++;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }

        Invoke(() => SetStatus(failed > 0
            ? $"Quick Sync: {synced} file(s) saved; {failed} could not be read."
            : $"Quick Sync complete: {synced} file(s) saved to {folder}."));
    }

    /// <summary>File names come from the device and shouldn't be trusted to build a
    /// path directly -- strip anything that isn't valid in a Windows file name.</summary>
    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }

    // ── Connection flow ───────────────────────────────────────────────────────

    /// <summary>
    /// After the Neo reboots back into keyboard mode, BD04 sometimes lands in a
    /// transient failed-start state purely from Windows' own driver re-selection -
    /// a soft device restart (not a reinstall) reliably clears it. Runs on a
    /// background thread; polls briefly since the physical re-enumeration isn't instant.
    /// </summary>
    private void ConnectAsync()
    {
        // Check driver state before attempting anything.
        var driverState = NeoDriverState.Detect();
        // Windows prunes device entries for unplugged hardware, so no entry for either mode
        // means there's no Neo attached - not that drivers need setting up.
        if (driverState.Hid == NeoDriverKind.NotSeen && driverState.Comms == NeoDriverKind.NotSeen)
        {
            Invoke(() =>
            {
                SetStatus("Neo not found. Plug in the Neo and click Connect again.");
                btnConnect.Text    = "Connect";
                btnConnect.Enabled = true;
            });
            return;
        }
        if (!driverState.HidReady)
        {
            Invoke(() =>
            {
                SetStatus($"Driver setup needed - BD04: {driverState.Hid}, BD01: {driverState.Comms}");
                using var dlg = new DriverSetupForm(driverState);
                dlg.ShowDialog(this);
                btnConnect.Text    = "Connect";
                btnConnect.Enabled = true;
            });
            return;
        }

        string logPath = Path.Combine(Path.GetTempPath(), "neosync_diag.txt");
        DateTime switchTime = DateTime.Now;

        // A cold BD04 (not yet WinUSB) needs its driver force-installed before anything else
        // can happen - that install+bind is the slow part (several seconds of real OS work),
        // not the mode switch itself. Do it here as an event-driven wait (arm the watcher,
        // then ask the service to install) instead of leaving it to SWITCH's own internal
        // WaitForWinUsb poll, so the UI can reflect it as its own distinct step and the
        // subsequent SWITCH call finds BD04 already ready and skips straight to sending bytes.
        // DriverError means WinUSB is bound but failed to start. INSTALL_BD04's install attempt
        // plus soft restart clears that in ~4s; SWITCH's own restart-only loop was observed to
        // take ~26s without clearing it, so route DriverError through here too.
        if (driverState.Hid != NeoDriverKind.WinUsb)
        {
            Invoke(() => SetStatus(driverState.Hid == NeoDriverKind.DriverError
                ? "Waking the Neo's USB driver\u2026"
                : "Installing WinUSB driver for the Neo\u2026", busy: true));
            Task<bool> bd04ArrivalTask = _deviceWatcher.WaitForArrivalAsync("vid_081e&pid_bd04", 15_000);
            string installResult = NeoSyncHelperClient.Send("INSTALL_BD04");
            DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Service INSTALL_BD04 \u2192 {installResult}\n");
            // Don't block on the arrival event here - in practice it often never fires for
            // this transition (observed 0-for-3 in real testing: a device recovering from a
            // failed driver start in-place isn't a fresh PnP arrival), so waiting on it was
            // just adding dead time before the code that actually works (below) ever got to
            // run. Log it if/when it resolves, but don't gate on it.
            _ = bd04ArrivalTask.ContinueWith(t =>
                DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] BD04 WinUSB arrival event observed={t.Result}\n"),
                TaskScheduler.Default);
        }

        // Arm the arrival watcher BEFORE calling SWITCH so a BD01 arrival event firing while
        // the (up to ~30s) pipe call is in flight can't be missed - the actual presence check
        // below then has a real OS-event-backed answer instead of re-polling the registry
        // blind for something the service already confirmed before returning "OK".
        Task<bool> bd01ArrivalTask = _deviceWatcher.WaitForArrivalAsync("vid_081e&pid_bd01", 30_000);

        // Step 1: mode switch via NeoSyncHelper service (LocalSystem; handles all driver ops).
        Invoke(() => SetStatus("Switching to transfer mode\u2026", busy: true));
        string switchResult = NeoSyncHelperClient.Send("SWITCH");
        bool switched = switchResult == "OK";
        string switchDiag = switchResult.StartsWith("FAIL:") ? switchResult[5..] : switchResult;
        DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Service SWITCH \u2192 {switchResult}\n");

        if (switched)
        {
            // Locate BD01 instance in the PnP registry once for per-iteration diagnostics.
            string? bd01Id = NeoUsbDiag.FindVidPidInstanceId("VID_081E&PID_BD01");
            DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] BD01 instanceId={bd01Id ?? "(not in registry)"}\n");

            // The service only returns OK once it has confirmed BD01 present, so this should
            // already be signaled or resolve near-instantly in theory - but in practice the
            // arrival event has been observed to never fire for this transition (BD01 shows
            // up already in CM_PROB_FAILED_START, and its recovery to STARTED is an in-place
            // driver-start retry, not a fresh device arrival). Don't block the poll loop below
            // on it - just log it asynchronously if it ever resolves.
            _ = bd01ArrivalTask.ContinueWith(t =>
                DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] BD01 arrival event observed={t.Result}\n"),
                TaskScheduler.Default);

            // Poll for up to 25 seconds; open immediately once the interface appears. This
            // remaining loop is no longer "has it arrived at all" (the watcher above already
            // answered that) - it's specifically for the handle-open settle window plus the
            // CM_PROB_FAILED_START self-heal below, both of which need periodic rechecking
            // regardless of arrival events.
            const int maxWaitMs = 25_000;
            const int pollMs    = 300;
            int elapsed = 0;
            NeoUsbTransport? earlyTransport = null;
            bool restartAttempted = false;

            while (elapsed < maxWaitMs)
            {
                earlyTransport = NeoUsbTransport.TryOpen(out string pollDiag);

                // Full diagnostic snapshot every poll iteration so we can see the exact state timeline.
                string cmInfo  = "cm=n/a";
                string cfgInfo = "cfg=n/a";
                string presInfo = "present=? phantom=?";
                if (bd01Id is not null)
                {
                    var (cmStatus, cmProblem) = NeoUsbDiag.GetDevNodeStatus(bd01Id);
                    uint cfgFlags = NeoUsbDiag.GetVidPidConfigFlags("VID_081E&PID_BD01");
                    cmInfo   = NeoUsbDiag.FormatCmStatus(cmStatus, cmProblem);
                    cfgInfo  = NeoUsbDiag.FormatCfgFlags(cfgFlags);
                    var (present, phantom) = NeoUsbDiag.GetDevicePresence(bd01Id);
                    presInfo = $"present={present} phantom={phantom}";

                    if ((cmStatus & 0x400u) != 0 && cmProblem == 10) // HAS_PROBLEM|FAILED_START
                    {
                        if (!restartAttempted)
                        {
                            restartAttempted = true;
                            NeoSyncHelperClient.Send($"RESTART_BD01 {bd01Id}");
                        }
                        else
                        {
                            // Restart didn't help - likely a competing driver (NeoManager etc.) won.
                            NeoSyncHelperClient.Send("FORCE_BD01");
                            restartAttempted = false; // allow one more restart after force-install
                        }
                    }
                }
                DiagnosticsSettings.AppendLog(logPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] BD01 t={elapsed}ms: {presInfo} {cmInfo} {cfgInfo} diag={pollDiag}\n");

                if (earlyTransport is not null) break;

                Invoke(() => SetStatus("Waiting for comms device\u2026", busy: true));
                Thread.Sleep(pollMs);
                elapsed += pollMs;
            }

            if (earlyTransport is not null)
            {
                DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] TryOpen=True (after switch, {elapsed}ms)\n");
                _device = new SynchronizedNeoDevice(new NeoDevice(earlyTransport));
                Invoke(() => SetStatus("Enumerating files\u2026", busy: true));
                _applets = _device.EnumerateApplets();
                uint earlyAvailRam = _device.GetAvailableRam();
                uint earlyAvailRom = _device.GetAvailableRom();
                Invoke(() => PopulateFileList(_applets, earlyAvailRam, earlyAvailRom));
                return;
            }

            DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Timeout after {maxWaitMs}ms\n");
            AppendPnpEvents(logPath, switchTime);
            Invoke(() => { SetStatus("BD01 did not respond. Click Connect again first; if it keeps failing, unplug and replug the Neo."); btnConnect.Text = "Connect"; btnConnect.Enabled = true; });
            return;
        }
        else
        {
            // Service already cleaned up BD04. Check if BD01 is already present from a prior session.
            bool alreadyPresent = NeoHidSwitcher.IsCommsDevicePresent();
            if (!alreadyPresent)
            {
                Invoke(() =>
                {
                    SetStatus($"Could not switch the Neo to transfer mode - {switchDiag}");
                    btnConnect.Text    = "Connect";
                    btnConnect.Enabled = true;
                });
                return;
            }
        }

        // Step 2: open bulk transport (device was already in comms mode).
        // Poll briefly - WinUSB may have just finished loading after a fresh install.
        const int step2MaxMs = 10_000;
        const int step2PollMs = 300;
        int step2Elapsed = 0;
        NeoUsbTransport? transport = null;
        string tryOpenDiag = string.Empty;

        while (step2Elapsed < step2MaxMs)
        {
            transport = NeoUsbTransport.TryOpen(out tryOpenDiag);
            if (transport is not null) break;
            Invoke(() => SetStatus("Opening device\u2026", busy: true));
            Thread.Sleep(step2PollMs);
            step2Elapsed += step2PollMs;
        }

        DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] TryOpen={transport is not null} - {tryOpenDiag}\n");
        if (transport is null)
        {
            Invoke(() =>
            {
                SetStatus($"Neo not found. [Switch: {switchDiag}]");
                btnConnect.Text    = "Connect";
                btnConnect.Enabled = true;
            });
            return;
        }

        _device = new SynchronizedNeoDevice(new NeoDevice(transport));

        // Step 3: enumerate applets
        Invoke(() => SetStatus("Enumerating files\u2026", busy: true));
        _applets = _device.EnumerateApplets();
        uint availRam = _device.GetAvailableRam();
        uint availRom = _device.GetAvailableRom();

        Invoke(() => PopulateFileList(_applets, availRam, availRom));
    }

    // ── File transfer helpers ─────────────────────────────────────────────────

    private static uint? GetFileSizeLimit(INeoDevice device, NeoApplet applet, int fileIndex,
        uint? availableRam = null)
    {
        if (device is VirtualNeoDevice virtualNeo)
            return virtualNeo.GetMaximumFileSize(applet, fileIndex);

        uint free = availableRam ?? device.GetAvailableRam();
        if (free == 0) return null; // A real Neo also reports zero when the query fails.
        return free > NeoWriteReserveBytes ? free - NeoWriteReserveBytes : 0;
    }

    private static byte[]? ReadFullFile(INeoDevice device, NeoApplet applet, int fileIndex,
        NeoFileAttributes? attributes = null)
    {
        attributes ??= device.GetFileAttributes(applet, fileIndex);
        if (attributes is null || attributes.AllocSize > MaxFileReadBytes) return null;

        // Request one extra byte when possible so stale attributes cannot silently truncate a file.
        int readLimit = (int)Math.Min(Math.Max((ulong)attributes.AllocSize, 65536UL) + 1, MaxFileReadBytes);
        byte[]? data = device.ReadFile(applet, fileIndex, readLimit);
        if (data is not null && data.Length == readLimit && attributes.AllocSize < readLimit)
        {
            CryptographicOperations.ZeroMemory(data);
            return null;
        }
        return data;
    }

    private void DownloadFile(NeoApplet applet, int fileIndex, string destPath)
    {
        INeoDevice? device = _device;
        byte[]? data = device is null ? null : ReadFullFile(device, applet, fileIndex);
        if (data is null || data.Length == 0)
        {
            Invoke(() => SetStatus("Download failed or file is empty."));
            return;
        }

        try
        {
            // AlphaWord stores text in Mac Roman encoding with 0x0D (CR) line endings.
            // Strip trailing null padding, decode as Mac Roman, normalise to Windows CRLF.
            string text = ConvertAlphaWordBytes(data);

            // Write directly to the user's chosen path - no temp files
            File.WriteAllText(destPath, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Invoke(() => SetStatus($"Saved to {destPath}"));
        }
        catch (Exception ex)
        {
            // e.g. destination file open/locked in another app, read-only, or permission denied.
            Invoke(() => SetStatus($"Could not save file: {ex.Message}"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    /// <summary>
    /// Converts raw AlphaWord file bytes to a clean Unicode string.
    /// Ported from ASAlphaWordFile::exportText() - Copyright (c) 2008-2013 tSoniq.
    /// </summary>
    private static string ConvertAlphaWordBytes(byte[] data)
    {
        // Strip trailing null/pad bytes
        int length = data.Length;
        while (length > 0 && (data[length - 1] == 0x00 || data[length - 1] == 0xa7)) length--;
        if (length == 0) return string.Empty;

        var sb = new System.Text.StringBuilder(length);
        int i = 0;

        while (i < length)
        {
            int code = data[i++];

            switch (code)
            {
                // ── Discard codes ──────────────────────────────────────────
                case 0xa4: continue;   // unused
                case 0xa7: continue;   // pad byte
                case 0x8f: continue;   // line-break hint (non-printing)
                case 0xa8: continue;   // unknown non-printing
                case 0xa9: continue;   // unknown (hides line)

                // ── Line-breaking space → regular space ────────────────────
                case 0x81:
                case 0xa1:
                    sb.Append(' ');
                    continue;

                // ── Line-breaking tab ──────────────────────────────────────
                case 0x8d:
                case 0xa3:
                    sb.Append('\t');
                    continue;

                // ── Line-breaking hyphen ───────────────────────────────────
                case 0xad:
                    sb.Append('-');
                    continue;

                // ── End of paragraph ──────────────────────────────────────
                case 0x0d:
                    sb.Append("\r\n");
                    continue;

                // ── Tab ───────────────────────────────────────────────────
                case 0x09:
                    sb.Append('\t');
                    continue;

                // ── Escape sequence { 0xb0, code, 0xb0 } ─────────────────
                case 0xb0:
                    if (i < length)
                    {
                        int escaped = data[i++];
                        if (i < length && data[i] == 0xb0) i++; // skip closing marker
                        AppendNeoChar(sb, escaped);
                    }
                    continue;
            }

            // Skip other unknown control codes in the 0xa1–0xbf range
            if (code >= 0xa1 && code <= 0xbf) continue;

            AppendNeoChar(sb, code);
        }

        return sb.ToString();
    }

    private static void AppendNeoChar(System.Text.StringBuilder sb, int code)
    {
        if (code is < 0 or > 255) return;
        sb.Append(NeoCharacterSet.NeoToUnicode[code]);
    }

    private void UploadFile(NeoApplet applet, int fileIndex, string srcPath)
    {
        // Read raw bytes first and try strict UTF-8 (throwOnInvalidBytes). If that fails, fall
        // back to CP1252 silently - same heuristic Notepad/browsers use for BOM-less files, and
        // CP1252 is close enough to the Neo's own character table that this fallback is lossless
        // in practice; genuinely untranslatable characters are handled by EncodeAlphaWordText.
        byte[] rawBytes;
        try { rawBytes = File.ReadAllBytes(srcPath); }
        catch (Exception ex)
        {
            Invoke(() => SetStatus($"Could not read file: {ex.Message}"));
            return;
        }

        string text;
        try
        {
            text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(rawBytes);
        }
        catch (DecoderFallbackException)
        {
            System.Text.Encoding cp1252Read;
            try { cp1252Read = System.Text.Encoding.GetEncoding(1252); }
            catch { cp1252Read = System.Text.Encoding.Latin1; }
            text = cp1252Read.GetString(rawBytes);
        }

        // Reject obviously binary content (null bytes are not valid in plain text)
        if (text.Contains('\0'))
        {
            Invoke(() => SetStatus("Upload cancelled: file appears to be binary, not plain text."));
            return;
        }

        byte[] data = EncodeAlphaWordText(text);

        INeoDevice? device = _device;
        if (device is null)
        {
            Invoke(() => SetStatus("Upload failed: no Neo connected."));
            CryptographicOperations.ZeroMemory(data);
            return;
        }
        uint? fileSizeLimit = GetFileSizeLimit(device, applet, fileIndex);
        if (fileSizeLimit is uint limit && data.Length > limit)
        {
            Invoke(() => SetStatus(
                $"Upload cancelled: encoded size {data.Length:N0} B exceeds the file limit of {limit:N0} B."));
            CryptographicOperations.ZeroMemory(data);
            return;
        }
        try
        {
            bool ok = device.WriteFile(applet, fileIndex, data);
            Invoke(() => SetStatus(ok ? "Upload complete." : "Upload failed."));
            if (ok)
            {
                // An uploaded file replaces the slot's previous file, so it doesn't inherit its theme.
                Invoke(() =>
                {
                    _fileThemes.Set(FileSettingsKey(fileIndex), null);
                    _fileEditorSettings.Set(FileSettingsKey(fileIndex), null);
                    fileList.UpdateFileTheme(fileIndex);
                });
                uint availRamAfter = device.GetAvailableRam();
                uint availRomAfter = device.GetAvailableRom();
                Invoke(() =>
                {
                    PopulateFileList(_applets, availRamAfter, availRomAfter);
                    RefreshPreviewLimits(device, availRamAfter);
                });
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    /// <summary>
    /// Converts a plain Unicode string to AlphaWord file bytes.
    /// Mirrors the encoding used by ASAlphaWordFile::importText.
    /// The Neo regenerates display break-hints on its own so we omit them here.
    /// </summary>
    internal static byte[] EncodeAlphaWordText(string text) => EncodeAlphaWordTextWithLength(text, out _);

    internal static byte[] EncodeAlphaWordTextWithLength(string text, out int contentBytes)
    {
        // Normalise to CR-only line endings (AlphaWord paragraph marker = 0x0D)
        text = text.Replace("\r\n", "\r").Replace("\n", "\r");

        var result = new List<byte>(Math.Max(text.Length + 64, AlphaWordMinimumFileBytes));

        foreach (char c in text)
        {
            NeoCharacterSet.TryEncode(c, out byte code, out bool escape);
            if (escape) { result.Add(0xb0); result.Add(code); result.Add(0xb0); }
            else result.Add(code);
        }

        contentBytes = result.Count;
        // Pad to minimum file size with the AlphaWord pad byte
        while (result.Count < AlphaWordMinimumFileBytes)
            result.Add(0xa7);

        return result.ToArray();
    }

    /// <summary>Deletes a file's content by writing an empty (pad-only) buffer -
    /// AlphaWord treats a file as empty once its AllocSize drops to MinSize.</summary>
    private void DeleteFile(NeoApplet applet, int fileIndex)
    {
        byte[] data = EncodeAlphaWordText(string.Empty);
        try
        {
            bool ok = _device?.WriteFile(applet, fileIndex, data) ?? false;
            Invoke(() => SetStatus(ok ? "File deleted." : "Delete failed."));
            if (ok)
            {
                Invoke(() =>
                {
                    _fileThemes.Set(FileSettingsKey(fileIndex), null);
                    _fileEditorSettings.Set(FileSettingsKey(fileIndex), null);
                    fileList.UpdateFileTheme(fileIndex);
                });
                uint availRam = _device?.GetAvailableRam() ?? 0;
                uint availRom = _device?.GetAvailableRom() ?? 0;
                Invoke(() =>
                {
                    PopulateFileList(_applets, availRam, availRom);
                    if (_device is { } current) RefreshPreviewLimits(current, availRam);
                });
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    // ── Diagnostics ───────────────────────────────────────────────────────────

    /// <summary>Appends Windows PnP/System event log entries since <paramref name="after"/> to the diag log.</summary>
    private static void AppendPnpEvents(string logPath, DateTime after)
    {
        var events = QueryRecentPnpEvents(after);
        DiagnosticsSettings.AppendLog(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] PnP events since switch ({events.Count}):\n");
        foreach (string ev in events)
            DiagnosticsSettings.AppendLog(logPath, ev + "\n");
    }

    private static List<string> QueryRecentPnpEvents(DateTime after)
    {
        var results = new List<string>();
        string afterXml = after.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss") + ".000Z";
        // XPath time filter - keeps the scan fast even on large logs.
        string xpathFilter = $"*[System[TimeCreated[@SystemTime>='{afterXml}']]]";
        string[] channels  = ["System", "Microsoft-Windows-Kernel-PnP/Configuration"];
        foreach (string channel in channels)
        {
            try
            {
                var eq = new System.Diagnostics.Eventing.Reader.EventLogQuery(
                    channel, System.Diagnostics.Eventing.Reader.PathType.LogName, xpathFilter);
                using var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(eq);
                System.Diagnostics.Eventing.Reader.EventRecord? rec;
                int count = 0;
                while ((rec = reader.ReadEvent()) is not null && count < 50)
                {
                    using (rec)
                    {
                        string msg = "";
                        try { msg = rec.FormatDescription() ?? ""; } catch { }

                        // These channels capture ALL system PnP activity, not just the Neo's --
                        // only keep entries that actually mention our device/driver, so an
                        // unrelated USB device (or anything else) plugged in during the same
                        // window doesn't end up in a diagnostic dump.
                        bool relevant = msg.Contains("081E", StringComparison.OrdinalIgnoreCase)
                            || msg.Contains("BD01", StringComparison.OrdinalIgnoreCase)
                            || msg.Contains("BD04", StringComparison.OrdinalIgnoreCase)
                            || msg.Contains("AlphaSmart", StringComparison.OrdinalIgnoreCase)
                            || msg.Contains("NeoSync", StringComparison.OrdinalIgnoreCase)
                            || msg.Contains("WinUSB", StringComparison.OrdinalIgnoreCase);
                        if (!relevant) continue;

                        if (msg.Length > 300) msg = msg[..300] + "…";
                        msg = msg.Replace('\r', ' ').Replace('\n', ' ');
                        results.Add($"  [{channel}] {rec.TimeCreated:yyyy-MM-dd HH:mm:ss.fff} {rec.ProviderName} Id={rec.Id}: {msg}");
                    }
                    count++;
                }
            }
            catch (Exception ex)
            {
                results.Add($"  [{channel}] query failed: {ex.Message}");
            }
        }
        return results;
    }

    private void CopyDiagnostics()
    {
        var state = NeoDriverState.Detect();
        string dump = NeoUsbDiag.BuildDumpString(state);

        // Append recent events (last 5 minutes) to the snapshot.
        var events = QueryRecentPnpEvents(DateTime.Now.AddMinutes(-5));
        var sb = new System.Text.StringBuilder(dump);
        sb.AppendLine($"PnP events (last 5 min): {events.Count}");
        foreach (string ev in events) sb.AppendLine(ev);
        dump = sb.ToString();

        // This is an explicit, one-off user action (distinct from the always-on/off
        // background logging toggle) -- clicking the button is itself the consent.
        string logPath = Path.Combine(Path.GetTempPath(), "neosync_diag.txt");
        DiagnosticsSettings.AppendLogAlways(logPath, dump);
        try { Clipboard.SetText(dump); } catch { }
        MessageBox.Show(this,
            "Diagnostic info copied to clipboard -- paste it into your bug report or support email.\r\n\r\n" +
            "This never includes the contents of any file on the Neo -- only USB/driver state, " +
            "timing, and command names.\r\n\r\n" +
            $"Also saved to:\n{logPath}",
            "NeoSync - Copy Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ── UI helpers ────────────────────────────────────────────────────────────

    private void PopulateFileList(List<NeoApplet> applets, uint? availRam = null, uint? availRom = null)
    {
        FileListEntry? selected = fileList.SelectedItem as FileListEntry;
        int scrollOffset = fileListView.ScrollOffset;
        fileList.BeginUpdate();
        try
        {
            fileList.ClearFiles();
            _fileInfo.Clear();
            uint alphaWordUsedBytes = 0;

            foreach (var applet in applets)
            {
                if (!applet.IsAlphaWord) continue;

                // The applet header's FileCount is not always reliable.
                // Fall back to GET_USED_SPACE for applets that report 0 in the header.
                int fileCount = applet.FileCount > 0
                    ? applet.FileCount
                    : (_device?.GetAppletFileCount(applet) ?? 0);

                var files = new List<FileListEntry>(fileCount);
                uint appletUsedBytes = 0;
                for (int i = 1; i <= fileCount; i++)
                {
                    NeoFileAttributes? attr = _device?.GetFileAttributes(applet, i);
                    string deviceName = attr?.FileName is { Length: > 0 } name ? name : $"File {i}";

                    // A short upload pads to the same 512-byte minimum block as MinSize itself, so
                    // AllocSize alone can't tell "short real content" apart from "genuinely empty" --
                    // read the actual content for AlphaWord files rather than trusting size alone.
                    FileTextStats stats = default;
                    string? preview = GetFilePreview(applet, i, attr, out stats);
                    bool hasContent = preview is not null || (attr is not null && attr.AllocSize > attr.MinSize);
                    string suffix = string.Empty;
                    if (attr is not null)
                    {
                        alphaWordUsedBytes += attr.AllocSize;
                        appletUsedBytes += attr.AllocSize;
                        // MinSize is a constant minimum block allocation (always 512 in practice),
                        // not the file's actual content size -- AllocSize is the one that varies
                        // per file, and equals MinSize exactly when the file has no content.
                        suffix = hasContent ? $"  ({FormatFileSize(attr.AllocSize)})" : "  (empty)";
                    }
                    files.Add(new FileListEntry(applet, i, FileDisplayName(i, deviceName) + suffix, preview ?? string.Empty));
                    _fileInfo[i] = new FileInfoSummary(deviceName, suffix, hasContent, stats,
                        attr is not null && (attr.Flags & NeoFileAttributes.FlagCurrent) != 0,
                        attr is not null && attr.Password.Length > 0);
                }

                // Only files actually consume text-storage RAM -- MinSize-only (empty) files
                // don't, so this reflects real usage, not just "file exists".
                string heading = fileCount > 0 ? $"{applet.Name}  ({FormatFileSize(appletUsedBytes)})" : applet.Name;
                fileList.Items.Add(new FileListEntry(applet, null, heading, string.Empty));
                fileList.Items.AddRange(files.ToArray());
            }

            fileList.CreateFileButtons();
            if (selected is not null)
                for (int i = 0; i < fileList.Items.Count; i++)
                    if (fileList.Items[i] is FileListEntry entry && entry.Applet == selected.Applet
                        && entry.FileIndex == selected.FileIndex)
                    {
                        fileList.SelectedIndex = i;
                        break;
                    }
            fileListView.ScrollOffset = scrollOffset;
            fileList_SelectedIndexChanged(fileList, EventArgs.Empty);

            bool hasFiles = applets.Any(a => a.FileCount > 0);
            SetStatus(hasFiles ? "Ready." : "Connected - no files found.");
            btnConnect.Text      = "Disconnect";
            btnConnect.Enabled   = true;
            btnQuickSync.PrimaryEnabled = true;
            if (availRam.HasValue)
                UpdateUsageBar(alphaWordUsedBytes, availRam.Value, availRom ?? 0);
        }
        finally
        {
            fileList.EndUpdate();
        }
    }

    private static string FormatFileSize(uint bytes)
        => bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.#} KB";

    /// <summary>Reads a file's content and returns a short first-words preview for its list
    /// section, plus whole-file text stats. Returns null if the file couldn't be read.</summary>
    private string? GetFilePreview(NeoApplet applet, int fileIndex, NeoFileAttributes? attributes,
        out FileTextStats stats, int maxWords = 8)
    {
        stats = default;
        INeoDevice? device = _device;
        if (device is null) return null;
        // Read the whole file so the info popup's counts aren't cut off at the default read size.
        byte[]? data = (attributes is not null ? ReadFullFile(device, applet, fileIndex, attributes) : null)
            ?? device.ReadFile(applet, fileIndex);
        if (data is null || data.Length == 0) return null;

        try
        {
            string text = ConvertAlphaWordBytes(data);
            stats = FileTextStats.From(text);
            string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return null;

            string shortPreview = string.Join(' ', words.Take(maxWords));
            if (words.Length > maxWords) shortPreview += " …";

            return shortPreview;
        }
        catch
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    private void SetStatus(string text, bool busy = false)
    {
        lblStatus.Text = text;
        lblStatusTip.SetToolTip(lblStatus, text); // full message on hover in case it's too long to fit
        _busy = busy;
        if (busy)
        {
            _busyPosition = -0.3f;
            _busyTimer.Start();
        }
        else
        {
            _busyTimer.Stop();
        }
        pnlUsageBar.Invalidate();
    }

    private void UpdateUsageBar(uint usedBytes, uint freeBytes, uint flashFreeBytes)
    {
        _usageUsedBytes = usedBytes;
        _usageFreeBytes = freeBytes;
        _flashFreeBytes = flashFreeBytes;
        _usageHasData   = true;
        pnlUsageBar.Invalidate();
    }

    private void HideUsageBar()
    {
        _usageHasData = false;
        pnlUsageBar.Invalidate();
    }

    // ── Per-file settings ─────────────────────────────────────────────────────

    private string FileSettingsKey(int fileIndex)
        => $"{(_device is VirtualNeoDevice ? "virtual" : "neo")}:alphaword:{fileIndex}";

    private string FileDisplayName(int fileIndex, string deviceName)
    {
        try
        {
            string? name = _fileNames.Get(FileSettingsKey(fileIndex));
            _fileNameReadErrorReported = false;
            return name is null ? deviceName : $"File {fileIndex} - {name}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            if (!_fileNameReadErrorReported)
            {
                _fileNameReadErrorReported = true;
                ReportFileNameError("read", ex);
            }
            return deviceName;
        }
    }

    private void ReportFileNameError(string action, Exception ex)
    {
        Trace.TraceWarning($"Could not {action} file names: {ex.Message}");
        MessageBox.Show(this, $"Could not {action} file names:\r\n{ex.Message}",
            "NeoSync - File Names", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void SetFileName(int fileIndex, string? name)
    {
        _fileNames.Set(FileSettingsKey(fileIndex), name);
        if (_fileInfo.TryGetValue(fileIndex, out FileInfoSummary? info))
        {
            string displayName = FileDisplayName(fileIndex, info.Name);
            fileList.UpdateFileLabel(fileIndex, displayName + info.LabelSuffix);
            if (_openPreviews.TryGetValue(fileIndex, out var open)) open.Form.Text = displayName;
        }
    }

    private void fileList_InfoRequested(FileListEntry entry)
    {
        int index = fileList.Items.IndexOf(entry);
        if (index >= 0 && entry.FileIndex is int fileIndex)
            ShowFileThemeMenu(index, fileIndex);
    }

    private void fileList_OpenRequested(FileListEntry entry)
    {
        if (entry.FileIndex is int fileIndex) OpenPreview(entry.Applet, fileIndex);
    }

    /// <summary>A small popup for file details, naming, and theme choices.</summary>
    private void ShowFileThemeMenu(int index, int fileIndex)
    {
        string key = FileSettingsKey(fileIndex);
        AppTheme? fileTheme = _fileThemes.Get(key);

        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
        if (_fileInfo.TryGetValue(fileIndex, out FileInfoSummary? info))
        {
            menu.Items.Add(new ToolStripControlHost(
                BuildFileInfoPanel(info with { Name = FileDisplayName(fileIndex, info.Name) },
                    menu.Font, LogicalToDeviceUnits(360)))
            {
                AutoSize = true, Margin = new Padding(8, 4, 8, 4), AccessibleName = "File details"
            });
            menu.Items.Add(new ToolStripSeparator());
        }
        bool previewOpen = _openPreviews.ContainsKey(fileIndex);
        var openPreview = new ToolStripMenuItem(previewOpen ? "Show preview editor" : "Open preview editor")
        {
            Font = new Font(menu.Font, FontStyle.Bold)
        };
        openPreview.Disposed += (_, _) => openPreview.Font.Dispose();
        menu.Items.Add(openPreview);
        var namingDevice = _device;
        bool nameAvailable = namingDevice is not null;
        string savedName = string.Empty;
        if (nameAvailable)
        {
            try
            {
                savedName = _fileNames.Get(key) ?? string.Empty;
                _fileNameReadErrorReported = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                nameAvailable = false;
                if (!_fileNameReadErrorReported)
                {
                    _fileNameReadErrorReported = true;
                    ReportFileNameError("read", ex);
                }
            }
        }
        var nameBox = new ToolStripTextBox
        {
            AutoSize = false, Width = LogicalToDeviceUnits(250), Text = savedName, Enabled = nameAvailable,
            MaxLength = FileNameSettings.MaxNameLength, AccessibleName = $"Name for File {fileIndex}",
            AccessibleDescription = "Name file, leave empty for default",
            ToolTipText = "Saved only in NeoSync. Enter or click away to save; leave blank for the default name."
        };
        var nameHint = new NamePlaceholderLabel
        {
            Text = nameBox.AccessibleDescription, AutoSize = true, UseMnemonic = false,
            AccessibleRole = AccessibleRole.None
        };
        nameBox.TextBox.AccessibleDescription = nameBox.AccessibleDescription;
        nameBox.TextBox.Controls.Add(nameHint);
        nameHint.Visible = nameBox.Text.Length == 0;
        nameBox.TextChanged += (_, _) => nameHint.Visible = nameBox.Text.Length == 0;

        void PositionNameHint()
        {
            nameHint.Location = new Point(nameBox.TextBox.LogicalToDeviceUnits(3),
                Math.Max(0, (nameBox.TextBox.ClientSize.Height - nameHint.Height) / 2));
        }
        nameBox.TextBox.SizeChanged += (_, _) => PositionNameHint();
        nameHint.SizeChanged += (_, _) => PositionNameHint();
        PositionNameHint();
        menu.Items.Add(nameBox);
        bool savingName = false, selectAllOnMouseUp = false;

        bool SaveName()
        {
            if (!nameAvailable || nameBox.Text == savedName) return true;
            if (savingName) return false;
            if (namingDevice is null || _device != namingDevice)
            {
                nameBox.Text = savedName;
                nameBox.Enabled = false;
                SetStatus("The Neo changed; the file name was not saved.");
                return true;
            }
            savingName = true;
            try
            {
                SetFileName(fileIndex, nameBox.Text);
                savedName = nameBox.Text.Trim();
                if (nameBox.Text != savedName) nameBox.Text = savedName;
                if (_fileInfo.TryGetValue(fileIndex, out FileInfoSummary? namedInfo)
                    && menu.Items.OfType<ToolStripControlHost>().FirstOrDefault()?.Control is TableLayoutPanel details
                    && details.GetControlFromPosition(0, 0) is Label title)
                    title.Text = FileDisplayName(fileIndex, namedInfo.Name);
                SetStatus($"File {fileIndex} name saved.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                ReportFileNameError("save", ex);
                BeginInvoke(() =>
                {
                    if (!nameBox.IsDisposed && menu.Visible) nameBox.Focus();
                });
                return false;
            }
            finally { savingName = false; }
        }

        nameBox.TextBox.GotFocus += (_, _) =>
        {
            nameBox.SelectAll();
            selectAllOnMouseUp = true;
        };
        nameBox.TextBox.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && selectAllOnMouseUp)
            {
                string text = nameBox.Text;
                BeginInvoke(() =>
                {
                    if (!nameBox.IsDisposed && nameBox.Focused && nameBox.Text == text) nameBox.SelectAll();
                });
            }
            selectAllOnMouseUp = false;
        };
        nameBox.KeyDown += (_, e) =>
        {
            selectAllOnMouseUp = false;
            if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape)
            {
                nameBox.Text = savedName;
                nameBox.SelectAll();
            }
            else SaveName();
        };
        nameBox.TextBox.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Escape) e.IsInputKey = true;
        };
        nameBox.TextBox.LostFocus += (_, _) =>
        {
            selectAllOnMouseUp = false;
            SaveName();
        };
        menu.Items.Add(new ToolStripSeparator());
        var picker = new ThemePicker { LabelOnTop = true, LabelText = "Theme" };
        menu.Items.Add(new ToolStripControlHost(picker)
        {
            AutoSize = true, Margin = new Padding(8, 4, 8, 4), AccessibleName = "File theme"
        });
        menu.Items.Add(new ToolStripSeparator());
        var followMain = new ToolStripMenuItem("Default (use main theme)") { Checked = fileTheme is null };
        menu.Items.Add(followMain);

        void SetFileTheme(AppTheme? theme)
        {
            _fileThemes.Set(key, theme);
            fileList.UpdateFileTheme(fileIndex);
            if (_openPreviews.TryGetValue(fileIndex, out var open)) open.Form.ApplyTheme(theme ?? _currentTheme);
            // The popup stays open so themes can be tried one after another.
            picker.SetSelection(theme);
            followMain.Checked = theme is null;
            ApplyPopupTheme(theme ?? _currentTheme);
        }

        // The popup belongs to the file, so it uses the file's theme rather than the main one.
        void ApplyPopupTheme(AppTheme theme)
        {
            ThemeManager.ApplyMenu(menu, theme);
            ThemeManager.Apply(nameBox.TextBox, theme);
            nameHint.BackColor = nameBox.TextBox.BackColor;
            nameHint.ForeColor = SystemInformation.HighContrast || theme.Palette is null
                ? SystemColors.GrayText
                : ClassicPalette.Blend(nameBox.TextBox.BackColor, nameBox.TextBox.ForeColor, 0.75);
            menu.Invalidate(true);
        }
        picker.ThemePicked += theme => SetFileTheme(theme);
        followMain.Click += (_, _) => SetFileTheme(null);
        // Clicking Default normally dismisses the popup; keep it open for theme selection.
        bool keepOpen = false;
        menu.ItemClicked += (_, e) => keepOpen = e.ClickedItem == followMain;
        menu.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && keepOpen) e.Cancel = true;
            else if (!SaveName()) e.Cancel = true;
            keepOpen = false;
        };
        if (fileList.Items[index] is FileListEntry entry)
            openPreview.Click += (_, _) => BeginInvoke(() => OpenPreview(entry.Applet, fileIndex));
        menu.Closed += (_, _) =>
        {
            if (IsDisposed || !IsHandleCreated)
            {
                menu.Dispose();
                return;
            }
            BeginInvoke(menu.Dispose);
            RefreshChromeAfterActivation();
        };

        // Read-only details and menu gutters do not move keyboard focus when clicked.
        void SaveNameOnClick(Control control)
        {
            control.MouseDown += (_, _) => SaveName();
            foreach (Control child in control.Controls) SaveNameOnClick(child);
        }
        foreach (ToolStripControlHost host in menu.Items.OfType<ToolStripControlHost>())
            if (host != nameBox) SaveNameOnClick(host.Control);
        menu.MouseDown += (_, e) =>
        {
            if (!nameBox.Bounds.Contains(e.Location)) SaveName();
        };

        picker.SetSelection(fileTheme);
        ApplyPopupTheme(fileTheme ?? _currentTheme);
        Rectangle infoButton = fileList.InfoButtonBounds(index);
        menu.Show(fileList, new Point(infoButton.Left, infoButton.Bottom + 2));
    }

    private sealed class NamePlaceholderLabel : Label
    {
        protected override void WndProc(ref Message m)
        {
            // Mouse input, including the native context menu, belongs to the text box.
            if (m.Msg == 0x0084) m.Result = new IntPtr(-1);
            else base.WndProc(ref m);
        }
    }

    private static Control BuildFileInfoPanel(FileInfoSummary info, Font baseFont, int maxNameWidth)
    {
        var table = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2,
            BackColor = Color.Transparent, Margin = Padding.Empty, Padding = Padding.Empty
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var title = new Label
        {
            Text = info.Name, AutoSize = true, UseMnemonic = false,
            Font = new Font(baseFont, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4),
            MaximumSize = new Size(maxNameWidth, 0)
        };
        title.Disposed += (_, _) => title.Font.Dispose();
        table.Controls.Add(title, 0, 0);
        table.SetColumnSpan(title, 2);

        void Row(string name, string value)
        {
            table.Controls.Add(new Label { Text = name, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 1, 12, 1) });
            table.Controls.Add(new Label { Text = value, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 1, 0, 1) });
        }
        if (info.HasContent)
        {
            Row("Words", info.Stats.Words.ToString("N0"));
            Row("Characters", info.Stats.Characters.ToString("N0"));
            Row("Paragraphs", info.Stats.Paragraphs.ToString("N0"));
        }
        else
        {
            Row("Contents", "Empty");
        }
        // The Neo flags the file it was last on - the one it shows when switched on.
        if (info.IsCurrent) Row("Active on Neo", "Yes");
        // Only whether the file is locked; the password itself is never shown.
        Row("Password", info.HasPassword ? "Set" : "None");
        return table;
    }

    private sealed record FileInfoSummary(string Name, string LabelSuffix, bool HasContent, FileTextStats Stats,
        bool IsCurrent, bool HasPassword);

    internal readonly record struct FileTextStats(int Words, int Characters, int Paragraphs)
    {
        /// <summary>Characters excludes line breaks; Paragraphs counts non-blank lines.</summary>
        public static FileTextStats From(string text)
        {
            int words = 0, characters = 0, paragraphs = 0;
            bool inWord = false, lineHasText = false;
            foreach (char c in text)
            {
                if (c is '\r' or '\n')
                {
                    if (lineHasText) paragraphs++;
                    lineHasText = false;
                    inWord = false;
                    continue;
                }
                characters++;
                if (char.IsWhiteSpace(c)) { inWord = false; continue; }
                lineHasText = true;
                if (!inWord) { words++; inWord = true; }
            }
            if (lineHasText) paragraphs++;
            return new FileTextStats(words, characters, paragraphs);
        }
    }
    private void pnlUsageBar_Paint(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Rectangle rect = pnlUsageBar.ClientRectangle;
        if (rect.Width <= 0 || rect.Height <= 0) return;
        ClassicPalette? palette = SystemInformation.HighContrast ? null : _currentTheme.Palette;

        Color trackColor    = palette?.Scrollbar     ?? SystemColors.ControlLight;
        Color fillColor     = palette?.Hilight       ?? Color.SteelBlue;
        Color borderColor   = palette?.ButtonShadow  ?? SystemColors.ControlDark;
        Color textColor     = palette?.WindowText    ?? SystemColors.ControlText;
        Color fillTextColor = palette?.HilightText   ?? SystemColors.ControlText;

        using (var bg = new SolidBrush(trackColor))
            g.FillRectangle(bg, rect);

        if (_busy)
        {
            // Doubles as the busy/marquee indicator so a second status-bar-hosted control
            // isn't needed - this space is otherwise idle whenever an operation is running.
            int blockWidth = Math.Max(20, rect.Width / 6);
            int blockX = (int)(_busyPosition * rect.Width);
            var blockRect = Rectangle.Intersect(new Rectangle(blockX, 0, blockWidth, rect.Height), rect);
            if (!blockRect.IsEmpty)
            {
                using Brush fg = palette is null
                    ? new SolidBrush(fillColor)
                    : new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(blockX, 0, blockWidth, Math.Max(1, rect.Height)),
                        palette.ActiveTitle, palette.GradientActiveTitle, System.Drawing.Drawing2D.LinearGradientMode.Horizontal);
                g.FillRectangle(fg, blockRect);
            }
        }
        else if (_usageHasData)
        {
            uint total = _usageUsedBytes + _usageFreeBytes;
            double fraction = total > 0 ? (double)_usageUsedBytes / total : 0;
            int fillWidth = (int)(rect.Width * fraction);
            var fillRect = new Rectangle(0, 0, fillWidth, rect.Height);
            using (var fill = new SolidBrush(fillColor))
                g.FillRectangle(fill, fillRect);

            int percentUsed = total > 0 ? (int)Math.Round(_usageUsedBytes * 100.0 / total) : 0;
            // _flashFreeBytes is fetched (GetAvailableRom()) but deliberately not shown here -
            // there's no way to query its total capacity or what's using it, so a flat
            // free-byte figure next to a real usage bar was more confusing than useful.
            string text = $"{percentUsed}% used \u2014 {FormatFileSize(_usageFreeBytes)} free of {FormatFileSize(total)}";
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var textBrush = new SolidBrush(textColor))
                g.DrawString(text, pnlUsageBar.Font, textBrush, rect, sf);
            if (fillTextColor != textColor && fillWidth > 0)
            {
                // Text over the filled part uses the selection text color, like a classic progress bar.
                var state = g.Save();
                g.SetClip(fillRect, System.Drawing.Drawing2D.CombineMode.Intersect);
                using var fillTextBrush = new SolidBrush(fillTextColor);
                g.DrawString(text, pnlUsageBar.Font, fillTextBrush, rect, sf);
                g.Restore(state);
            }
        }
        using var border = new Pen(borderColor);
        g.DrawRectangle(border, 0, 0, rect.Width - 1, rect.Height - 1);
    }

    private sealed class UsageBarPanel : Panel
    {
        public UsageBarPanel() => SetStyle(ControlStyles.ResizeRedraw
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
    }
}

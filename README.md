# NeoSync

![NeoSync screenshot](docs/screenshot.png)

A Windows tool for the AlphaSmart Neo and Neo2. It connects over USB, switches
the device into transfer mode, and lets you download or upload AlphaWord text
files without needing the original AlphaSmart Manager software.

This is an independent, unofficial project. It is not affiliated with or
endorsed by Renaissance Learning or AlphaSmart.

## What it does

- Connects to a Neo over USB and switches it from keyboard mode into file
  transfer mode automatically.
- Lists the AlphaWord files on the device, with size and a short content
  preview. The window can shrink to one file plus its heading, while keeping
  all toolbar buttons visible with a little extra space on the right.
- Downloads and uploads files as plain text.
- Quick Sync: one click to pull every file on the device into a folder on
  your PC, backing up whatever was already there first. Physical Neos default
  to `Documents\NeoSync`; the Virtual Neo keeps its own folder, defaulting to
  `Documents\VirtualNeoSync`.
- Installs its own WinUSB driver for the device, since Windows blocks direct
  USB access to a device that is enumerated as a keyboard.
- Optional classic Windows 2000-style color themes, picked from the same
  swatch picker in the Advanced menu and the preview editor. Each theme uses
  its original scheme's color roles (title bars, buttons, window, selection,
  menus, tooltips, scrollbars, and disabled text). Themes cover the main and
  preview window interiors; on Windows 11, their active and inactive title bars
  and borders are colored while retaining the native window frame. Windows 10
  keeps its standard title bar and border.

## Requirements

- Windows 10 or later, 64-bit.
- An AlphaSmart Neo or Neo2.
- Administrator rights for the one-time driver install (the installer asks
  for this itself; day-to-day use afterward does not require running as
  admin).

## Installing

Download the latest installer from the [Releases page](https://github.com/linksdeity/NeoSync/releases) and run it.

The installer isn't code-signed yet, so Windows SmartScreen will likely show
a "Windows protected your PC" warning when you run it. This is expected for
a small unsigned tool, not a sign that anything is wrong. Click "More info",
then "Run anyway" to proceed.

If Windows 11's **Smart App Control** is enabled, it may block the installer
outright with no "run anyway" option at all ("Smart App Control blocked an
app that may be unsafe"). If you hit this, you'll need to temporarily turn
it off to install:

1. Open **Windows Security** > **App & browser control** > **Smart App
   Control settings**, and set it to **Off**.
2. Run the installer as normal.
3. Turn Smart App Control back **On** afterward from the same settings page.
   Recent Windows updates allow it to be re-enabled this way without needing
   a clean install.

Once running, the installer will:

1. Ask you to accept a short disclaimer (this is unofficial, third-party
   software, use at your own risk).
2. Install a signed WinUSB driver for the Neo's two USB modes.
3. Ask you to connect or reconnect the Neo so it can do the first mode
   switch.

After that, the Neo will no longer work as a plain USB keyboard on that PC,
since NeoSync's driver replaces the keyboard driver in order to talk to the
device directly. This can be undone from Advanced > Repair NeoSync > Remove
WinUSB drivers in the app, followed by unplugging and replugging the Neo.

## Using it

Open NeoSync, plug in the Neo, and click Connect. Once connected, select a
file in the list and click Download or Upload, or use Quick Sync to pull
everything at once. Advanced options -- repairing or removing drivers,
diagnostic logging, checking for updates, and color themes -- are under the
Advanced menu. Driver and service troubleshooting is consolidated under
Advanced > Repair NeoSync.

Each file has a permanent rounded card with its name, size, and a short text preview.
Space between cards keeps the files visually separate.
There are no collapse controls: all file sections stay available, with smooth,
theme-colored scrolling when needed. Click a file's text to select it, or use its **Info** and **Open** buttons.
A marker at the left shows the selected file without hiding its theme.

### Virtual Neo

No Neo handy? Advanced > **Connect to Virtual Neo** connects to a simulated Neo
instead. It has the AlphaWord applet's eight files, and everything works as it does
with a real Neo: the file list, the preview editor and Save, Download, Upload,
Delete, and Quick Sync. Saves that would exceed the simulated Neo's memory (about
400 KB of text across all files) are refused, as they would be on a real device. Click
Disconnect to leave it; the window title shows "Virtual Neo" while it's connected.

The virtual files persist between sessions in `%APPDATA%\NeoSync\VirtualNeo`, stored
unencrypted in the Neo's own AlphaWord format (not plain text).

## Using the text preview editor

NeoSync has a built in text previewer and editor (refered to as the "preview editor"), for the files stored on it. To access it, click **Open** beside the file or double-click its name or short text preview in the AlphaWord file list. A new window will load containing the full text of the file.

In the preview editor you can review a file's full text before downloading it - and also make edits. It can even use it as a streamlined text editor for writing. To save the file after making edits click "Save", this saves your changes to the file stored on the Neo directly. Click "Download" to download the current text file to your computer (this includes any changes you've made in the preview editor, even if you have not clicked 'Save' yet).

The preview editor has buttons for increasing and decreasing the font size, as well as a palette of quick themes to help make reading text easier. A file follows the theme selected in the Advanced menu until you pick one for it in the preview editor; NeoSync then remembers that file's theme and applies it to its section in the main window. Click a file's **Info** button to see its word, character, and paragraph counts (plus whether it is the Neo's active file and whether it has a password), open it in the preview editor, choose a different theme for it, or choose **Default (use main theme)** to have it follow the main theme again. Several files can be open in preview editors at once; opening a file that is already open brings its window to the front, and Upload and Delete are blocked for a file while its preview is open. File themes are saved on the computer and remembered between Neo connections, even for blank files. Because Neo files are identified only by their slot, a file's theme is forgotten when NeoSync deletes the file or replaces it with an upload, so a new file in that slot starts with the main theme. Editing and saving a file keeps its theme. The AlphaWord Plus heading is informational; only the file cards can be selected.

Use the always-visible name field in a file's **Info** menu to edit its local label.
When it is empty, the field shows a faded reminder that the default name will be used.
The existing name is selected for easy replacement. Press Enter or click away to save,
press Escape to cancel, or leave the name blank to restore its default.
Names are saved on this computer and stay with the file number when
its contents are deleted or replaced. Virtual Neo and physical Neo names are separate;
physical Neos share the same numbered-slot names. These labels do not rename files on the
Neo or change the names used by Download and Quick Sync.

The editor toolbar includes **Spelling**, **Lines**, and **Stripes** tools; theme swatches sit
in a palette below the editor. Its bottom bar shows a live word count, the percentage of the
file's current save limit used, and the remaining encoded bytes. The counter returns after
temporary status messages. Other files affect the limit; on a physical Neo it is an estimate
based on reported free RAM, with a 1 KB safety margin. Spelling is
on by default and checks the existing text as well as subsequent edits;
it uses the spelling resources available for your Windows input language. Font size and the
Spelling, Lines, and Stripes choices are saved per file slot on the computer and restored
when you reopen a preview, reconnect the Neo, or restart NeoSync. Like file themes, these
choices reset when NeoSync deletes or uploads a replacement file; editing and saving
preserves them. Virtual Neo settings are kept separate from physical Neo settings. Right-click
an underlined word for suggestions or **Ignore All**; repeated words such as "the the" are
also underlined, with an option to delete the repeat. Windows cannot spell-check words of 64 or more letters,
so those get a dotted underline meaning "not checked" rather than a red squiggle; hover over or right-click one for a note. Lines adds numbers for newline-separated lines in a shaded margin beside the text. Stripes alternates the background of each
line, so a line that wraps keeps one color until the next line break. Lines and Stripes start off. These display
aids do not change the text saved to the Neo or downloaded to your computer.

## To-do

1. Allow drag and drop text files.
2. Support applet files.
3. Support Neo system updates.
4. Add more functionality to the preview editor (character/word count, etc).

## Building from source

Requires the .NET 10 SDK and Inno Setup 7.

```powershell
dotnet build NeoSync.slnx -c Release
```

To build the full installer (publishes the app and the background service,
then compiles the Inno Setup script):

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version "0.9.10"
```

This requires a pre-signed WinUSB driver package in `installer\driver\`. See
`installer\driver\create-driver-package.ps1` to generate one (needs a code
signing certificate).

See `NOTES.md` for protocol details, architecture notes, and known issues.

## How it works, briefly

The Neo has two USB personalities: it enumerates as a keyboard by default,
and switches into a bulk transfer mode on request. NeoSync sends that
switch command, then talks to the device using AlphaSmart's file transfer
protocol to list, read, and write files. A small background service
(NeoSyncHelper) handles the driver installation and mode switching, since
those operations need administrator rights that the main app does not
otherwise require.

## Credits

NeoSync's understanding of the USB protocol and file formats was developed
by reading two existing open source projects as reference:

- [AlphaSync](https://github.com/tSoniq/alphasync), a macOS tool for the same
  hardware.
- [neotools](https://github.com/rbanffy/neotools), a Linux command-line tool
  for the same hardware.

No code from either project was copied. See `THIRD_PARTY_LICENSES.txt` for
full attribution.

## License

MIT. See `LICENSE`.

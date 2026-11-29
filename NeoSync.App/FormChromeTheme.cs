using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace NeoSync.App;

internal static class FormChromeTheme
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DefaultColor = unchecked((int)0xFFFFFFFF);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int valueSize);

    private const uint GwOwner = 4;

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    public static void Apply(Form form, AppTheme theme)
    {
        if (!form.IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

        bool highContrast = SystemInformation.HighContrast;
        ClassicPalette? palette = highContrast ? null : theme.Palette;
        int captionColor = DefaultColor;
        int borderColor = DefaultColor;
        int textColor = DefaultColor;
        int darkMode = highContrast ? 0 : GetSystemDarkMode();

        if (palette is not null)
        {
            bool active = IsCaptionActive(form);
            Color caption = active ? palette.ActiveTitle : palette.InactiveTitle;
            Color foreground = active ? palette.TitleText : palette.InactiveTitleText;

            captionColor = ToColorRef(caption);
            borderColor = ToColorRef(caption);
            textColor = ToColorRef(foreground);
            darkMode = Luminance(caption) < 140 ? 1 : 0;
        }

        SetAttribute(form, DwmwaUseImmersiveDarkMode, darkMode);
        SetAttribute(form, DwmwaBorderColor, borderColor);
        SetAttribute(form, DwmwaCaptionColor, captionColor);
        SetAttribute(form, DwmwaTextColor, textColor);
    }

    // Clicking inside an open dropdown (such as the theme swatches in the Advanced menu)
    // activates the dropdown's popup window, but the form it belongs to should still look active.
    private static bool IsCaptionActive(Form form)
    {
        IntPtr active = GetActiveWindow();
        if (active == form.Handle) return true;
        return active != IntPtr.Zero &&
            Control.FromHandle(active) is ToolStripDropDown &&
            GetWindow(active, GwOwner) == form.Handle;
    }

    private static void SetAttribute(Form form, int attribute, int value)
    {
        int result = DwmSetWindowAttribute(form.Handle, attribute, ref value, sizeof(int));
        if (result != 0)
            Trace.TraceWarning($"DwmSetWindowAttribute({attribute}) failed with HRESULT 0x{result:X8}.");
    }

    private static int GetSystemDarkMode()
    {
        object? value = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme",
            1);
        return value is int lightTheme && lightTheme == 0 ? 1 : 0;
    }

    private static int ToColorRef(Color color) => color.R | color.G << 8 | color.B << 16;

    private static double Luminance(Color color) =>
        0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
}

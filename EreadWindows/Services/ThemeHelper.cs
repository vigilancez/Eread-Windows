using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace EreadWindows.Services;

/// <summary>
/// Centralized theme colors and Win32/AppWindow dark chrome helper so dynamically styled
/// code-behind elements stay consistent with App.xaml ThemeDictionaries.
/// </summary>
public static class ThemeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyWindowChromeTheme(IntPtr hwnd, AppWindowTitleBar? titleBar, bool isDark)
    {
        try
        {
            int useDark = isDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
        }
        catch
        {
            // Ignore on older OS builds
        }

        if (titleBar is null) return;

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 241, 245, 249);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 148, 163, 184);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(28, 255, 255, 255);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(44, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = Colors.White;
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 15, 23, 42);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 100, 116, 139);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(24, 15, 23, 42);
            titleBar.ButtonHoverForegroundColor = Color.FromArgb(255, 15, 23, 42);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(40, 15, 23, 42);
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(255, 15, 23, 42);
        }
    }

    public static SolidColorBrush AccentBlueBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 59, 130, 246) : Color.FromArgb(255, 37, 99, 235));

    public static SolidColorBrush AccentSoftBgBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 23, 37, 84) : Color.FromArgb(255, 239, 246, 255));

    public static SolidColorBrush AccentSoftFgBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 147, 197, 253) : Color.FromArgb(255, 29, 78, 216));

    public static SolidColorBrush TextPrimaryBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 241, 245, 249) : Color.FromArgb(255, 15, 23, 42));

    public static SolidColorBrush TextSecondaryBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 148, 163, 184) : Color.FromArgb(255, 71, 85, 105));

    public static SolidColorBrush TextMutedBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 100, 116, 139) : Color.FromArgb(255, 148, 163, 184));

    public static SolidColorBrush SurfaceBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 30, 41, 59) : Colors.White);

    public static SolidColorBrush BorderBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 51, 65, 85) : Color.FromArgb(255, 226, 232, 240));

    public static SolidColorBrush CardBorderBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 71, 85, 105) : Color.FromArgb(255, 203, 213, 225));

    public static SolidColorBrush SplitterIdleBgBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 51, 65, 85) : Color.FromArgb(255, 226, 232, 240));

    public static SolidColorBrush SplitterHoverBgBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 30, 64, 175) : Color.FromArgb(255, 147, 197, 253));

    public static SolidColorBrush SplitterGripIdleBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 100, 116, 139) : Color.FromArgb(255, 148, 163, 184));

    public static SolidColorBrush SplitterGripHoverBrush(bool isDark) =>
        new(isDark ? Color.FromArgb(255, 147, 197, 253) : Color.FromArgb(255, 37, 99, 235));

    public static (SolidColorBrush Bg, SolidColorBrush Fg) StatusSuccessColors(bool isDark) => isDark
        ? (new SolidColorBrush(Color.FromArgb(255, 20, 83, 45)), new SolidColorBrush(Color.FromArgb(255, 134, 239, 172)))
        : (new SolidColorBrush(Color.FromArgb(255, 220, 252, 231)), new SolidColorBrush(Color.FromArgb(255, 21, 128, 61)));

    public static (SolidColorBrush Bg, SolidColorBrush Fg) StatusInfoColors(bool isDark) => isDark
        ? (new SolidColorBrush(Color.FromArgb(255, 23, 37, 84)), new SolidColorBrush(Color.FromArgb(255, 147, 197, 253)))
        : (new SolidColorBrush(Color.FromArgb(255, 239, 246, 255)), new SolidColorBrush(Color.FromArgb(255, 29, 78, 216)));

    public static (SolidColorBrush Bg, SolidColorBrush Fg) StatusWarnColors(bool isDark) => isDark
        ? (new SolidColorBrush(Color.FromArgb(255, 69, 26, 3)), new SolidColorBrush(Color.FromArgb(255, 252, 211, 77)))
        : (new SolidColorBrush(Color.FromArgb(255, 254, 243, 199)), new SolidColorBrush(Color.FromArgb(255, 146, 64, 14)));

    public static (SolidColorBrush Bg, SolidColorBrush Fg) StatusNeutralColors(bool isDark) => isDark
        ? (new SolidColorBrush(Color.FromArgb(255, 39, 52, 73)), new SolidColorBrush(Color.FromArgb(255, 148, 163, 184)))
        : (new SolidColorBrush(Color.FromArgb(255, 241, 245, 249)), new SolidColorBrush(Color.FromArgb(255, 71, 85, 105)));
}


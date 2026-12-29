using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Sync;

/// <summary>
/// The site's colors (app/src/styles/tokens.css on the site repo), light or dark to match Windows.
/// Hover and NavSelected are Sync's own, stronger than the site's (sync #63).
/// Read when the window opens; a theme change shows the next time it opens.
/// </summary>
public sealed record Theme(
    bool Dark, Color Page, Color Sidebar, Color Panel, Color Raised, Color Hover, Color NavSelected, Color Border, Color BorderStrong,
    Color Text, Color TextMuted, Color Brand, Color Button, Color ButtonHover, Color ButtonText, Color EmberText)
{
    public static readonly Theme DarkTheme = new(true,
        Hex("#0b0e13"), Hex("#0f131a"), Hex("#131820"), Hex("#1a2029"), Hex("#212833"), Hex("#18283f"), Hex("#212833"), Hex("#2c3441"),
        Hex("#e6ebf2"), Hex("#9da8b8"), Hex("#5b9cf5"), Hex("#f2703f"), Hex("#ff7b45"), Hex("#1c0b04"), Hex("#f2703f"));

    public static readonly Theme LightTheme = new(false,
        Hex("#e4e9f0"), Hex("#dae1ea"), Hex("#f6f8fb"), Hex("#ffffff"), Hex("#e9eef4"), Hex("#c4d5ee"), Hex("#cfd7e2"), Hex("#bcc7d5"),
        Hex("#0f1623"), Hex("#46505f"), Hex("#255fc0"), Hex("#c24a14"), Hex("#a83f10"), Hex("#ffffff"), Hex("#a63a0a"));

    public static Theme Current()
    {
        // Missing on older Windows: dark is the site's default too.
        var light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 0) is int value && value == 1;
        return light ? LightTheme : DarkTheme;
    }

    private static Color Hex(string hex) => ColorTranslator.FromHtml(hex);

    // The site's font, built into the exe (Fonts\, SIL Open Font License, its OFL.txt built in too) so the
    // download is one file. Static Regular and SemiBold
    // files because GDI can't pick weights out of the variable font. Segoe UI, the site's own fallback,
    // if they can't be loaded.
    private static readonly PrivateFontCollection fonts = LoadFonts();
    public static Font Body { get; } = Make("Onest", "Segoe UI", 10f);
    /// <summary>The site's smallest size (--text-xs, 12 px), for small print like the version.</summary>
    public static Font Small { get; } = Make("Onest", "Segoe UI", 9f);
    public static Font Strong { get; } = Make("Onest SemiBold", "Segoe UI Semibold", 10f);
    public static Font Title { get; } = Make("Onest SemiBold", "Segoe UI Semibold", 15f);
    public static Font Stat { get; } = Make("Onest SemiBold", "Segoe UI Semibold", 18f);

    /// <summary>The app's logo at the size asked for; the .ico holds 16 to 256 px.</summary>
    public static Icon Logo(Size size)
    {
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("Sync.ico")!;
        return new Icon(stream, size);
    }

    private static PrivateFontCollection LoadFonts()
    {
        var collection = new PrivateFontCollection();
        foreach (var file in new[] { "Onest-Regular.ttf", "Onest-SemiBold.ttf" })
        {
            using var stream = typeof(Theme).Assembly.GetManifestResourceStream($"Fonts.{file}");
            if (stream is null) continue;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            // Both GDI+ and GDI read the font from this memory for as long as the app runs, so it is never freed.
            var data = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, data, bytes.Length);
            collection.AddMemoryFont(data, bytes.Length);
            // WinForms labels draw with GDI, which only sees fonts added this way too.
            uint added = 0;
            _ = AddFontMemResourceEx(data, (uint)bytes.Length, IntPtr.Zero, ref added);
        }
        return collection;
    }

    private static Font Make(string family, string fallback, float size) =>
        fonts.Families.FirstOrDefault(f => f.Name == family) is { } found ? new(found, size) : new(fallback, size);

    [DllImport("gdi32.dll")]
    private static extern IntPtr AddFontMemResourceEx(IntPtr data, uint length, IntPtr reserved, ref uint added);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    /// <summary>Whether the window shows keyboard focus: Windows hides it until the keyboard is used. Asking changes nothing.</summary>
    public static bool ShowsFocus(IntPtr window)
    {
        const int queryUiState = 0x129, hideFocus = 1;
        return ((int)SendMessage(window, queryUiState, 0, 0) & hideFocus) == 0;
    }

    public static void ShowFocus(IntPtr window)
    {
        const int changeUiState = 0x127, clear = 2, hideFocus = 1;
        _ = SendMessage(window, changeUiState, (hideFocus << 16) | clear, 0);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Dark title bar to match a dark window (Windows 10 2004 and later; ignored before).</summary>
    public void StyleTitleBar(IntPtr hwnd)
    {
        const int useImmersiveDarkMode = 20;
        var on = Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, useImmersiveDarkMode, ref on, sizeof(int));
    }
}

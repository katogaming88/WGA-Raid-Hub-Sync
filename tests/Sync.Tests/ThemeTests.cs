namespace Sync.Tests;

public class ThemeTests
{
    // The fonts are built into the exe, with nothing beside it to fall back on, so the
    // app must find Onest in its own resources rather than drawing in Segoe UI.
    [Fact]
    public void OnestLoadsFromTheExe()
    {
        Assert.Equal("Onest", Theme.Body.FontFamily.Name);
        Assert.Equal("Onest SemiBold", Theme.Strong.FontFamily.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ButtonsAndTheSidebarAreReadable(bool dark)
    {
        var t = dark ? Theme.DarkTheme : Theme.LightTheme;
        // Text needs 4.5:1 against what's behind it; icons and the keyboard's ring need 3:1 (WCAG AA).
        foreach (var (text, behind) in new[]
        {
            (t.ButtonText, t.Button), (t.ButtonText, t.ButtonHover), (t.Text, t.Raised), (t.Text, t.Hover),
            (t.Text, t.Sidebar), (t.Text, t.NavSelected), (t.Brand, t.Panel), (t.Brand, t.Hover),
            (t.EmberText, t.Sidebar), (t.EmberText, t.Hover),
        })
            Assert.True(Contrast(text, behind) >= 4.5, $"{text} on {behind}: {Contrast(text, behind):0.00}");
        foreach (var behind in new[] { t.Sidebar, t.NavSelected, t.Panel })
            Assert.True(Contrast(t.Brand, behind) >= 3, $"{t.Brand} on {behind}: {Contrast(t.Brand, behind):0.00}");
    }

    private static double Contrast(System.Drawing.Color a, System.Drawing.Color b)
    {
        static double Part(byte c) => c / 255.0 is var v && v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        static double Light(System.Drawing.Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        var (x, y) = (Light(a) + 0.05, Light(b) + 0.05);
        return Math.Max(x, y) / Math.Min(x, y);
    }
}

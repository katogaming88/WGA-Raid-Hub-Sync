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
}

using System.Windows.Forms;

namespace Sync.Tests;

public sealed class WowFoldersTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("sync-tests-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string MakeRetail()
    {
        var retail = Path.Combine(root, "World of Warcraft", "_retail_");
        Directory.CreateDirectory(retail);
        File.WriteAllText(Path.Combine(retail, "Wow.exe"), "");
        return retail;
    }

    [Fact]
    public void AcceptsRetailOrTheFolderAboveIt()
    {
        var retail = MakeRetail();
        Assert.Equal(retail, WowFolders.Normalize(retail));
        Assert.Equal(retail, WowFolders.Normalize(Path.GetDirectoryName(retail) + "\\"));
    }

    [Fact]
    public void RefusesFoldersWithoutWowExe()
    {
        Assert.Null(WowFolders.Normalize(root));
        Assert.Null(WowFolders.Normalize(""));
        Assert.Null(WowFolders.Normalize(Path.Combine(root, "missing")));
    }

    [Fact]
    public void RefusesALinkToTheGameFolder()
    {
        var retail = MakeRetail();
        var link = Path.Combine(root, "link");
        // Directory symlinks need admin or Developer Mode; CI runners have it.
        try { Directory.CreateSymbolicLink(link, retail); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        Assert.Null(WowFolders.Normalize(link));
    }

    [Fact]
    public void ListsAccountsWithTheirCharacters()
    {
        var retail = MakeRetail();
        var account = Path.Combine(retail, "WTF", "Account", "KATO#1");
        Directory.CreateDirectory(Path.Combine(account, "SavedVariables"));
        Directory.CreateDirectory(Path.Combine(account, "Stormrage", "Katorri"));
        Directory.CreateDirectory(Path.Combine(account, "Stormrage", "Alt"));
        Directory.CreateDirectory(Path.Combine(account, "Area 52", "Bank"));
        Directory.CreateDirectory(Path.Combine(retail, "WTF", "Account", "EMPTY"));
        // Account-wide saved data sits beside the accounts; it isn't one.
        Directory.CreateDirectory(Path.Combine(retail, "WTF", "Account", "SavedVariables"));

        var accounts = WowFolders.ListAccounts(retail);

        Assert.Equal(["EMPTY", "KATO#1"], accounts.Select(a => a.Name));
        Assert.Empty(accounts[0].Characters);
        Assert.Equal(["Alt-Stormrage", "Bank-Area 52", "Katorri-Stormrage"], accounts[1].Characters);
    }

    [Fact]
    public void CharactersAreListedMostRecentlyPlayedFirst()
    {
        var retail = MakeRetail();
        var realm = Path.Combine(retail, "WTF", "Account", "KATO#1", "Stormrage");
        Directory.CreateDirectory(Path.Combine(realm, "Never"));
        foreach (var (name, day) in new[] { ("Old", 1), ("New", 2) })
        {
            var saved = Directory.CreateDirectory(Path.Combine(realm, name, "SavedVariables")).FullName;
            var file = Path.Combine(saved, "Addon.lua");
            File.WriteAllText(file, "");
            File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc));
        }

        Assert.Equal(["New-Stormrage", "Old-Stormrage", "Never-Stormrage"],
            WowFolders.ListAccounts(retail).Single().Characters);
    }

    [Fact]
    public void NoAccountsBeforeFirstLogin() => Assert.Empty(WowFolders.ListAccounts(MakeRetail()));

    [Fact]
    public void DescribeShowsThreeCharactersThenACount()
    {
        var account = new GameAccount("KATO#1", "", ["A-R", "B-R", "C-R", "D-R", "E-R"]);
        Assert.Equal("A-R, B-R, C-R, +2 more", MainWindow.Describe(account, []));
        Assert.Equal("", MainWindow.Describe(new GameAccount("EMPTY", "", []), []));
    }

    [Fact]
    public void DescribeShowsTheCharactersLinkedOnRaidHub()
    {
        var account = new GameAccount("KATO#1", "", ["A-R", "B-R", "C-R", "D-R", "Fxd-Area 52"]);
        Assert.Equal("D-R, Fxd-Area 52, +3 more", MainWindow.Describe(account, ["fxd-Area52", "D-R", "Elsewhere-R"]));
        Assert.Equal("A-R, B-R, C-R, +2 more", MainWindow.Describe(account, ["Elsewhere-R"]));
    }

    [Fact]
    public void AnOlderSettingsFileStillOpensTheWindow()
    {
        // Files saved before the window existed have neither field.
        var path = Path.Combine(root, "old.json");
        File.WriteAllText(path, """{ "WowFolder": "C:\\x", "Accounts": [] }""");
        var loaded = Settings.Load(path);
        Assert.False(loaded.StartInTray);
        Assert.False(loaded.TrayNoteShown);
    }

    [Fact]
    public void ClosingTheWindowQuitsUnlessTheOfficerKeepsItRunning()
    {
        // Also for a file saved before the choice existed.
        var path = Path.Combine(root, "close.json");
        File.WriteAllText(path, """{ "Accounts": [], "TrayNoteShown": true }""");
        var settings = Settings.Load(path);
        Assert.False(settings.CloseToTray);

        settings.CloseToTray = true;
        Assert.True(settings.TrySave(path));
        Assert.True(Settings.Load(path).CloseToTray);
    }

    [Fact]
    public void APageIsRedrawnOnlyFromWhatChanged()
    {
        static Panel Page(string first = "Teams", bool ticked = false, long id = 1, bool refresh = true)
        {
            var row = new Panel();
            row.Controls.Add(new CheckBox { Text = "Phoenix", Tag = id, Checked = ticked });
            var page = new Panel();
            page.Controls.Add(new Label { Text = first });
            page.Controls.Add(row);
            if (refresh) page.Controls.Add(new Button { Text = "Refresh" });
            return page;
        }
        static int Same(Panel a, Panel b) => MainWindow.SameUpTo(a.Controls, b.Controls);

        Assert.Equal(3, Same(Page(), Page())); // Nothing changed: nothing is rebuilt.
        Assert.Equal(0, Same(Page(), Page(first: "Loading")));
        Assert.Equal(1, Same(Page(), Page(ticked: true)));
        Assert.Equal(1, Same(Page(), Page(id: 2))); // Another team with the same name.
        Assert.Equal(2, Same(Page(), Page(refresh: false)));

        // A box the officer just ticked is already right on screen.
        var shown = Page();
        ((CheckBox)shown.Controls[1].Controls[0]).Checked = true;
        Assert.Equal(3, Same(shown, Page(ticked: true)));
    }

    [Fact]
    public void FocusComesBackToTheSameButtonOrNone()
    {
        static Button B(string text, string? tag = null) => new() { Text = text, Tag = tag };

        // Every account has a Hide: the one in the same place, not the first.
        Button[] hides = [B("Hide"), B("Hide")];
        Assert.Same(hides[1], MainWindow.Again(B("Hide"), 1, hides));
        // Things above it came or went.
        Button[] moved = [B("Choose game folder..."), B("Hide")];
        Assert.Same(moved[1], MainWindow.Again(B("Hide"), 0, moved));
        // Its name changes when pressed.
        Button[] toggled = [B("Hide hidden accounts (1)", "hidden accounts")];
        Assert.Same(toggled[0], MainWindow.Again(B("Show hidden accounts (1)", "hidden accounts"), 0, toggled));
        // Refresh is gone while teams load. Its neighbor must not take its place: the next Space would press it.
        Assert.Null(MainWindow.Again(B("Refresh"), 0, [B("Write now")]));
        // A radio ticks itself on focus, so a team's box must never hand over to its radio.
        using var box = new CheckBox { Text = "Phoenix", Tag = 1L };
        using var radio = new RadioButton { Text = "Phoenix", Tag = 1L };
        Assert.Null(MainWindow.Again(box, 0, [radio]));
    }

    [Fact]
    public void TheWindowUsesTheSitesFont()
    {
        // Falling back to Segoe UI is silent, so a missing or renamed font file would go unnoticed.
        Assert.Equal("Onest", Theme.Body.Name);
        Assert.Equal("Onest SemiBold", Theme.Title.Name);
    }

    [Fact]
    public void TheLogoHasTheTrayAndWindowSizes()
    {
        using var small = Theme.Logo(new System.Drawing.Size(16, 16));
        using var large = Theme.Logo(new System.Drawing.Size(32, 32));
        Assert.Equal(16, small.Width);
        Assert.Equal(32, large.Width);
    }

    [Fact]
    public void NeedsALookNamesWhatIsMissing()
    {
        Assert.Empty(TrayApp.NeedsALook(@"C:\wow", @"C:\wow", accountsTicked: 1));
        Assert.Contains("No game accounts ticked", TrayApp.NeedsALook(@"C:\wow", @"C:\wow", 0)[0]);
        Assert.Contains("Couldn't find World of Warcraft", TrayApp.NeedsALook(null, null, 0)[0]);
        Assert.Contains(@"Can't find the game folder (D:\wow)", TrayApp.NeedsALook(null, @"D:\wow", 3)[0]);
    }

    [Fact]
    public void HiddenAccountsAreLeftOutOfTheVisibleList()
    {
        GameAccount[] all = [new("A", "a", []), new("B", "b", [])];

        Assert.Equal(["A"], TrayApp.Visible(all, ["B"]).Select(a => a.Name));
        Assert.Equal(2, TrayApp.Visible(all, []).Count);
    }

    [Fact]
    public void SettingsRoundTripAndSurviveABadFile()
    {
        var path = Path.Combine(root, "s", "settings.json");
        new Settings { WowFolder = @"C:\x", Accounts = ["KATO#1"], HiddenAccounts = ["OLD"] }.TrySave(path);
        var loaded = Settings.Load(path);
        Assert.Equal(@"C:\x", loaded.WowFolder);
        Assert.Equal(["KATO#1"], loaded.Accounts);
        Assert.Equal(["OLD"], loaded.HiddenAccounts);

        File.WriteAllText(path, """{ "WowFolder": null, "Accounts": null }""");
        Assert.Empty(Settings.Load(path).Accounts);
        Assert.Empty(Settings.Load(path).HiddenAccounts);

        File.WriteAllText(path, "{ not json");
        Assert.Null(Settings.Load(path).WowFolder);
    }

    [Fact]
    public void SaveReportsFailureInsteadOfThrowing()
    {
        // A file where the settings folder should be: the write can't happen.
        var blocker = Path.Combine(root, "blocked");
        File.WriteAllText(blocker, "");
        Assert.False(new Settings().TrySave(Path.Combine(blocker, "settings.json")));
    }

    [Fact]
    public void RefusesAMalformedPath() => Assert.Null(WowFolders.Normalize("C:\\bad\0path"));

    [Fact]
    public void ListsNothingThroughALinkedWtfFolder()
    {
        var retail = MakeRetail();
        Directory.CreateDirectory(Path.Combine(root, "elsewhere", "Account", "OTHER"));
        // Directory symlinks need admin or Developer Mode; CI runners have it.
        try { Directory.CreateSymbolicLink(Path.Combine(retail, "WTF"), Path.Combine(root, "elsewhere")); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        Assert.Empty(WowFolders.ListAccounts(retail));
    }
}

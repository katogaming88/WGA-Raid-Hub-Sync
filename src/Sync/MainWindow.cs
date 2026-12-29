using System.Diagnostics;

namespace Sync;

/// <summary>
/// Sync's window: a sidebar of pages, with Settings at its foot. Built fresh each time it opens,
/// so it always shows the current picks and the current Windows theme.
/// </summary>
public sealed class MainWindow : Form
{
    private static readonly string[] Pages = ["Overview", "Teams", "Game accounts", "Uploads", "Activity"];

    private readonly TrayApp app;
    private readonly Theme t = Theme.Current();
    private readonly FlowLayoutPanel nav = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly Label title = new() { AutoSize = true, Font = Theme.Title };
    private readonly FlowLayoutPanel shown = new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, Padding = new Padding(24, 8, 24, 24),
    };
    /// <summary>The page being built, off screen. Render moves what changed onto <see cref="shown"/>.</summary>
    private Panel body = new();
    private string? drawnPage;
    private readonly FlatButton settingsNav;
    /// <summary>In the sidebar only while a newer version is out.</summary>
    private readonly FlatButton updateNav;
    private const string UpdatePageName = "Update available";
    private const string Downloading = "Downloading the update. Keep this window open: Sync closes and reopens by itself.";
    private IEnumerable<FlatButton> NavButtons => nav.Controls.Cast<FlatButton>().Append(updateNav).Append(settingsNav);
    /// <summary>"1.0.0", without the commit hash .NET appends.</summary>
    private static string Version => Application.ProductVersion.Split('+')[0];
    private string page = Pages[0];

    public MainWindow(TrayApp app)
    {
        this.app = app;
        settingsNav = NavButton("Settings");
        updateNav = NavButton(UpdatePageName);
        updateNav.ForeColor = t.EmberText;
        Text = "WGA Raid Hub Sync";
        Icon = Theme.Logo(SystemInformation.IconSize);
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        // Sized for the screen here: nothing else scales the window up at 125% or 150%.
        ClientSize = LogicalToDeviceUnits(new Size(860, 560));
        // At 200% that can be taller than the screen.
        Height = Math.Min(Height, Screen.PrimaryScreen?.WorkingArea.Height ?? Height);
        MinimumSize = LogicalToDeviceUnits(new Size(640, 420));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = t.Panel;
        ForeColor = t.Text;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(200)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var sidebar = new Panel { Dock = DockStyle.Fill, BackColor = t.Sidebar, Margin = Padding.Empty, Padding = new Padding(0, 16, 0, 0) };
        sidebar.Controls.Add(nav);
        var brand = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(14, 0, 0, 0), WrapContents = false };
        // Drawn down from 64 px so it stays sharp when Windows scales the window up.
        using (var logo = Theme.Logo(new Size(64, 64)))
            brand.Controls.Add(new PictureBox
            {
                Image = logo.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size(24, 24), Margin = new Padding(0, 0, 8, 0),
            });
        brand.Controls.Add(new Label
        {
            Text = "Raid Hub Sync", Font = Theme.Strong, ForeColor = t.Brand,
            AutoSize = true, Margin = new Padding(0, 3, 0, 0),
        });
        sidebar.Controls.Add(brand);
        // Added before Settings so it docks above it.
        updateNav.Dock = DockStyle.Bottom;
        sidebar.Controls.Add(updateNav);
        // Settings sits alone at the foot of the sidebar, apart from the pages about syncing.
        settingsNav.Dock = DockStyle.Bottom;
        sidebar.Controls.Add(settingsNav);
        // Added after Settings so it docks below it, keeping Settings off the window edge.
        sidebar.Controls.Add(new Label
        {
            Text = $"Version {Version}", Font = Theme.Small, ForeColor = t.TextMuted, Dock = DockStyle.Bottom,
            Height = 36, Padding = new Padding(16, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft,
        });
        layout.Controls.Add(sidebar, 0, 0);
        layout.Controls.Add(Rule(vertical: true), 1, 0);

        var header = new Panel { Dock = DockStyle.Top, Height = LogicalToDeviceUnits(64), Padding = new Padding(24, 16, 16, 0) };
        title.Dock = DockStyle.Fill; // Docked, so the header's padding lines it up with the page below.
        title.Padding = new Padding(3, 3, 0, 0);
        header.Controls.Add(title);

        var main = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        main.Controls.Add(shown);
        main.Controls.Add(header);
        layout.Controls.Add(main, 2, 0);
        Controls.Add(layout);

        foreach (var name in Pages) nav.Controls.Add(NavButton(name));

        // Deferred: a tick's own CheckedChanged triggers this, and Render replaces that checkbox.
        Action changed = () => { if (IsHandleCreated) BeginInvoke(Render); };
        app.Changed += changed;
        FormClosed += (_, _) => app.Changed -= changed;
        HandleCreated += (_, _) => t.StyleTitleBar(Handle);
        Render();
    }

    private void Render()
    {
        updateNav.Visible = app.NewVersion is not null;
        if (app.NewVersion is null && page == UpdatePageName) page = Pages[0]; // Withdrawn while its page was open.
        body = new Panel { ForeColor = t.Text }; // The window's own color, so what inherits it compares equal.
        switch (page)
        {
            case "Overview": Overview(); break;
            case "Teams": Teams(); break;
            case "Game accounts": GameAccounts(); break;
            case "Uploads": Uploads(); break;
            case "Activity": Activity(); break;
            case "Settings": SettingsPage(); break;
            case UpdatePageName: UpdatePage(); break;
        }

        // Most redraws are background work with nothing new for this page. Whatever is the same stays on screen
        // untouched, so it can't flicker; only the first difference and what's below it are replaced.
        var samePage = page == drawnPage;
        var same = samePage ? SameUpTo(shown.Controls, body.Controls) : 0;
        if (same < shown.Controls.Count || same < body.Controls.Count)
        {
            // The rebuilt part gets keyboard focus back on the same checkbox or button.
            var focused = ActiveControl as ButtonBase;
            var at = Buttons(shown).ToList().IndexOf(focused!);
            var keyboard = Theme.ShowsFocus(Handle);
            var scrolled = shown.VerticalScroll.Value;
            shown.SuspendLayout();
            foreach (var old in shown.Controls.Cast<Control>().Skip(same).ToList()) old.Dispose();
            shown.Controls.AddRange([.. body.Controls.Cast<Control>().Skip(same)]);
            shown.ResumeLayout();
            shown.AutoScrollPosition = new Point(0, samePage ? scrolled : 0);
            if (focused is { IsDisposed: true })
            {
                // Gone altogether (Refresh while it loads): back to this page's sidebar item. Never to a neighbor,
                // which the next Space would press, or which ticks itself on focus as a radio button does.
                (Again(focused, at, Buttons(shown).ToList()) ?? NavButtons.First(b => b.Text == page)).Focus();
            }
            // The first look at a new control makes Windows Forms hide the keyboard's ring in the whole window.
            if (keyboard) Theme.ShowFocus(Handle);
        }
        body.Dispose();
        if (samePage) return;
        drawnPage = title.Text = page;
        foreach (var button in NavButtons) button.Selected = button.Text == page;
    }

    /// <summary>The rebuilt version of a button, box or radio: the one in the same place, since every account has a Hide, else the first like it.</summary>
    internal static ButtonBase? Again(ButtonBase old, int at, IReadOnlyList<ButtonBase> now)
    {
        // A tag names it where the text doesn't: a team's id, or the button that reads Show and then Hide.
        bool Like(ButtonBase? b) => b?.GetType() == old.GetType() && Equals(b.Tag, old.Tag) && (old.Tag is not null || b.Text == old.Text);
        return Like(now.ElementAtOrDefault(at)) ? now[at] : now.FirstOrDefault(Like);
    }

    private static IEnumerable<ButtonBase> Buttons(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => c is ButtonBase b ? [b] : Buttons(c));

    /// <summary>How many controls from the top show the same thing. The ones on screen are read live, so a box just ticked counts as ticked.</summary>
    internal static int SameUpTo(Control.ControlCollection a, Control.ControlCollection b) =>
        a.Cast<Control>().Zip(b.Cast<Control>()).TakeWhile(p => Same(p.First, p.Second)).Count();

    private static bool Same(Control a, Control b) =>
        a.GetType() == b.GetType() && a.Text == b.Text && a.ForeColor == b.ForeColor && Equals(a.Tag, b.Tag)
        && Checked(a) == Checked(b) && a.Controls.Count == b.Controls.Count && SameUpTo(a.Controls, b.Controls) == a.Controls.Count;

    private static bool? Checked(Control c) => (c as CheckBox)?.Checked ?? (c as RadioButton)?.Checked;

    // Made once and restyled on each Render, so a click never disposes the button it came from.
    private FlatButton NavButton(string name)
    {
        var button = new FlatButton(t, ButtonLook.Nav, name, NavGlyphs[name])
        {
            Width = LogicalToDeviceUnits(200), Height = LogicalToDeviceUnits(40), Margin = Padding.Empty,
        };
        // Teams are read fresh each time the page is opened.
        button.Click += (_, _) => { page = name; if (name is "Teams" or "Game accounts") _ = app.RefreshTeamsAsync(); Render(); };
        return button;
    }

    // Segoe MDL2 Assets ships with Windows 10 and 11: Home, People, Game, Upload, History, Settings.
    private static readonly Dictionary<string, char> NavGlyphs = new()
    {
        ["Overview"] = '', ["Teams"] = '', ["Game accounts"] = '',
        ["Uploads"] = '', ["Activity"] = '', ["Settings"] = '',
        [UpdatePageName] = DownloadGlyph,
    };

    // More from the same font, for the buttons.
    private const char LinkGlyph = '\uE71B', CancelGlyph = '\uE711', DownloadGlyph = '\uE896', RefreshGlyph = '\uE72C',
        FolderGlyph = '\uED25', HideGlyph = FlatButton.CrossedEye, ShowGlyph = FlatButton.Eye, SaveGlyph = '\uE74E', WebGlyph = '\uE774';

    private void Overview()
    {
        var accounts = NotHidden(app.Accounts());
        var ticked = accounts?.Count(a => app.Settings.Accounts.Contains(a.Name)) ?? 0;

        // The ember Sync now button joins this line with the uploads (sync #2-#4): there's nothing to sync
        // before them, and a disabled button's text can't be colored to read on these panels.
        Line(app.Status, Theme.Strong, top: 4);
        if (app.LinkNote is not null) Line(app.LinkNote, color: t.EmberText);
        if (app.Linking)
        {
            Line("Keep this window open until you've approved it.");
            PageButton("Cancel linking", CancelGlyph, app.CancelLink);
        }
        else if (!app.IsLinked) PageButton("Link to Raid Hub", LinkGlyph, () => _ = app.LinkAsync(), look: ButtonLook.Main);
        // The tray menu can start it from any page, and closing the window would stop it.
        if (app.Updating) Line(Downloading, top: 12);
        // With a version waiting, its own page says what went wrong.
        if (app.NewVersion is null && app.UpdateNote is not null) Line(app.UpdateNote, color: t.EmberText, top: 8);
        body.Controls.Add(new Panel { Height = 12, Width = 1, Margin = Padding.Empty });
        body.Controls.Add(Rule());

        var stats = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 16, 0, 16) };
        Stat(stats, accounts is null ? "?" : $"{ticked} of {accounts.Count}", "game accounts ticked");
        Stat(stats, app.TeamsTicked is { } teams ? teams.ToString() : "None", "teams synced");
        Stat(stats, app.LastUploadUtc is { } last ? When(last) : "Never", "last upload");
        body.Controls.Add(stats);
        body.Controls.Add(Rule());

        // Unread teams (still loading, or the site was unreachable) aren't counted as "none ticked".
        var needs = TrayApp.NeedsALook(app.Folder, app.Settings.WowFolder, ticked,
            app.IsLinked || app.Linking, app.Settings.KeyRefused, app.TeamsTicked ?? 1);
        if (needs.Count == 0) return; // Nothing to flag: no heading over an empty list.
        Line("Needs a look", Theme.Strong, top: 16);
        foreach (var item in needs) Line(item, color: t.EmberText);
    }

    private void UpdatePage()
    {
        Line($"Version {app.NewVersion} is out. You have {Version}.", Theme.Strong, top: 4);
        if (app.Updating) Line(Downloading);
        else
        {
            Line("Sync closes, installs it and reopens by itself.", color: t.TextMuted);
            PageButton("Update now", DownloadGlyph, () => _ = app.UpdateAsync(), top: 4, look: ButtonLook.Main);
        }
        if (app.UpdateNote is not null) Line(app.UpdateNote, color: t.EmberText, top: 8);
    }

    private void Teams()
    {
        if (!app.IsLinked)
        {
            Line(app.Settings.KeyRefused
                ? "Signed out of Raid Hub. Link again from Overview."
                : "Link to Raid Hub on Overview first.");
            return;
        }
        // Read fresh each time the page opens. Render runs again as this reads, so it asks only once.
        if (app.Teams is null && !app.TeamsLoading && !app.TeamsFailed) _ = app.RefreshTeamsAsync();

        if (app.Teams is { Count: > 0 } teams)
        {
            Line("Teams to sync", Theme.Strong);
            foreach (var team in teams)
            {
                var box = new CheckBox
                {
                    Text = team.Name, Tag = team.Id, AutoSize = true, Margin = new Padding(0, 6, 0, 0),
                    Checked = app.Settings.Teams.Contains(team.Id),
                };
                box.CheckedChanged += (_, _) => app.SetTeam(team.Id, box.Checked);
                body.Controls.Add(box);
            }
        }
        else if (app.TeamsLoading) Line("Loading your teams...", color: t.TextMuted);
        else if (app.TeamsFailed) Line("Couldn't load your teams. Check your connection.", color: t.EmberText);
        else if (app.Teams is not null) Line("You're not on the loot council of any team.");

        PriorityPick();

        if (app.TeamsFailed && app.Teams is not null)
            Line("Couldn't refresh. Showing the last list.", color: t.EmberText, top: 8);
        if (!app.TeamsLoading) PageButton("Refresh", RefreshGlyph, () => _ = app.RefreshTeamsAsync(), top: 16);
    }

    private void Stat(TableLayoutPanel stats, string value, string label)
    {
        var cell = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Margin = new Padding(0, 0, 48, 0) };
        cell.Controls.Add(new Label { Text = value, Font = Theme.Stat, AutoSize = true, Margin = Padding.Empty });
        cell.Controls.Add(new Label { Text = label, ForeColor = t.TextMuted, AutoSize = true, Margin = Padding.Empty });
        stats.Controls.Add(cell);
    }

    private void GameAccounts()
    {
        Line(app.Folder is not null ? $"Game folder: {app.Folder}"
            : app.Settings.WowFolder is not null ? $"Game folder not available: {app.Settings.WowFolder}"
            : "World of Warcraft folder not found");
        PageButton("Choose game folder...", FolderGlyph, () => app.ChooseFolder(this), top: 4, bottom: 12);
        if (app.Folder is null) return;

        body.Controls.Add(Rule());
        var all = app.Accounts();
        var accounts = NotHidden(all);
        Line(accounts is null ? "Can't read the game accounts in this folder."
            : all!.Count == 0 ? "No game accounts yet. Log into the game once."
            : "Game accounts to sync", Theme.Strong, top: 16);
        foreach (var account in accounts ?? [])
            AccountRow(account, hidden: false);

        var hiddenAccounts = all?.Except(accounts ?? []).ToList() ?? [];
        if (hiddenAccounts.Count == 0) return;
        PageButton($"{(showHidden ? "Hide" : "Show")} hidden accounts ({hiddenAccounts.Count})", showHidden ? HideGlyph : ShowGlyph,
            () => { showHidden = !showHidden; Render(); }, top: 12, tag: "hidden accounts");
        if (showHidden)
            foreach (var account in hiddenAccounts) AccountRow(account, hidden: true);
    }

    private bool showHidden;

    /// <summary>The accounts not hidden, or null when the folder can't be read.</summary>
    private List<GameAccount>? NotHidden(IReadOnlyList<GameAccount>? all) =>
        all is null ? null : TrayApp.Visible(all, app.Settings.HiddenAccounts);

    private void AccountRow(GameAccount account, bool hidden)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        if (hidden) row.Controls.Add(new Label { Text = account.Name, ForeColor = t.TextMuted, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 4, 0) });
        else
        {
            var box = new CheckBox
            {
                Text = account.Name, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 4, 0),
                Checked = app.Settings.Accounts.Contains(account.Name),
            };
            box.CheckedChanged += (_, _) => app.SetAccount(account.Name, box.Checked);
            row.Controls.Add(box);
        }
        var button = new FlatButton(t, ButtonLook.Quiet, hidden ? "Unhide" : "Hide", hidden ? ShowGlyph : HideGlyph) { Margin = Padding.Empty };
        button.Click += (_, _) => app.HideAccount(account.Name, !hidden);
        row.Controls.Add(button);
        body.Controls.Add(row);
        // On their own wrapped line: beside the name they pushed Hide off the window.
        if (account.Characters.Count > 0) Line(Describe(account, app.LinkedCharacters), color: t.TextMuted);
    }

    /// <summary>
    /// "Katorri-Stormrage, Alt-Stormrage, +3 more", so it's clear which account is which: the characters linked on
    /// Raid Hub, or with none of those here, the three most recently played.
    /// </summary>
    internal static string Describe(GameAccount account, IEnumerable<string> linked)
    {
        // Raid Hub and the game's folders don't always agree on a realm's spaces or capitals.
        static string Key(string name) => name.Replace(" ", "");
        var keys = linked.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = account.Characters.Where(c => keys.Contains(Key(c))).ToList();
        if (names.Count == 0) names = account.Characters.Take(3).ToList();
        var rest = account.Characters.Count - names.Count;
        if (rest > 0) names.Add($"+{rest} more");
        return string.Join(", ", names);
    }

    /// <summary>Which ticked team's priority data goes into the game: the main addon keeps one dataset.</summary>
    private void PriorityPick()
    {
        var ticked = app.TickedTeams;
        if (ticked.Count == 0) return;
        body.Controls.Add(new Panel { Height = 12, Width = 1, Margin = Padding.Empty });
        body.Controls.Add(Rule());
        Line("In-game priority data", Theme.Strong, top: 16);
        Line("The game holds one team's priority data at a time. It loads at your next login or /reload.", color: t.TextMuted);
        if (ticked.Count == 1) Line(ticked[0].Name);
        else
        {
            foreach (var team in ticked)
            {
                var radio = new RadioButton
                {
                    Text = team.Name, Tag = team.Id, AutoSize = true, Margin = new Padding(0, 6, 0, 0),
                    Checked = team.Id == app.PriorityTeamId,
                };
                radio.CheckedChanged += (_, _) => { if (radio.Checked && team.Id != app.PriorityTeamId) app.SetPriorityTeam(team.Id); };
                body.Controls.Add(radio);
            }
        }
        PageButton("Write now", SaveGlyph, () => _ = app.WritePriorityAsync(asked: true), top: 8, look: ButtonLook.Main);
    }

    private void Uploads()
    {
        Line("In-game priority data", Theme.Strong);
        Line(app.PriorityNote ?? (app.IsLinked ? "Not written yet." : "Link to Raid Hub on Overview first."));
        if (app.PriorityAt is { } at) Line(When(at), color: t.TextMuted);
        body.Controls.Add(new Panel { Height = 12, Width = 1, Margin = Padding.Empty });
        body.Controls.Add(Rule());

        Line("From the game", Theme.Strong, top: 16);
        Line("Sent a few seconds after you log out or /reload.", color: t.TextMuted);
        if (!app.IsLinked) Line("Link to Raid Hub on Overview first.");
        else if (app.Settings.Accounts.Count == 0) Line("Tick a game account under Game accounts.");
        else
            foreach (var account in app.Settings.Accounts.Order(StringComparer.OrdinalIgnoreCase))
            {
                Line(account, Theme.Strong, top: 8);
                Status("Addon data", app.UploadStatus, account);
                Status("Loot history", app.LootStatus, account);
            }
    }

    private void Activity()
    {
        Line("What Sync did, newest first. Checks that found nothing new aren't listed.", color: t.TextMuted);
        if (app.Settings.Activity.Count == 0) Line("Nothing yet.", top: 8);
        foreach (var entry in app.Settings.Activity)
        {
            Line(entry.Text, top: 12);
            Line(When(entry.AtUtc), color: t.TextMuted);
        }
        body.Controls.Add(new Panel { Height = 12, Width = 1, Margin = Padding.Empty }); // Room under the last one when scrolled down.
    }

    private void Status(string label, IReadOnlyDictionary<string, UploadStatus> all, string account)
    {
        if (all.TryGetValue(account, out var status))
        {
            // A status with a line per team reads better under its label than after it.
            if (status.Text.Contains(Environment.NewLine)) { Line($"{label}:"); Line(status.Text); }
            else Line($"{label}: {status.Text}");
            Line(When(status.AtUtc), color: t.TextMuted);
        }
        else Line($"{label}: checking...", color: t.TextMuted);
    }

    /// <summary>"12:18 PM" for today, "Dec 1, 12:18 PM" for any other day.</summary>
    internal static string When(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("h:mm tt") : local.ToString("MMM d, h:mm tt");
    }

    // The game folder is chosen on Game accounts. Check for updates and What's new come with the
    // installer (sync #5).
    private void SettingsPage()
    {
        if (app.IsLinked)
        {
            Line("Linked to Raid Hub.", Theme.Strong);
            Line("Unlink removes the key from this computer. Remove the device on your Raid Hub profile too.", color: t.TextMuted);
            PageButton("Unlink", CancelGlyph, app.Unlink);
            body.Controls.Add(Rule());
        }
        Option("Start with Windows", TrayApp.StartsWithWindows, on => TrayApp.StartsWithWindows = on);
        Option("Start minimized to the tray", app.Settings.StartInTray, on =>
        {
            app.Settings.StartInTray = on;
            app.Save();
        });
        Line("Starts in the tray. Click its icon to open this window.", color: t.TextMuted);
        body.Controls.Add(new Panel { Height = 12, Width = 1, Margin = Padding.Empty });
        body.Controls.Add(Rule());

        Line("When I close the window", Theme.Strong, top: 16);
        foreach (var (text, toTray) in new[] { ("Quit Sync", false), ("Keep running in the tray", true) })
        {
            var radio = new RadioButton
            {
                Text = text, AutoSize = true, Margin = new Padding(0, 6, 0, 0), Checked = toTray == app.Settings.CloseToTray,
            };
            radio.CheckedChanged += (_, _) => { if (radio.Checked && toTray != app.Settings.CloseToTray) app.SetCloseToTray(toTray); };
            body.Controls.Add(radio);
        }
        Line("Sync only sends and updates data while it's running.", color: t.TextMuted);
        body.Controls.Add(new Panel { Height = 12, Width = 1, Margin = Padding.Empty });
        body.Controls.Add(Rule());

        PageButton("Open Sync's data folder", FolderGlyph, () =>
        {
            var folder = Path.GetDirectoryName(Settings.DefaultPath)!;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }, top: 16);
        PageButton("Open Raid Hub", WebGlyph, () => Process.Start(new ProcessStartInfo(TrayApp.SiteUrl) { UseShellExecute = true }));
    }

    private void Option(string text, bool on, Action<bool> set)
    {
        var box = new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        box.CheckedChanged += (_, _) => set(box.Checked);
        body.Controls.Add(box);
    }

    private void PageButton(string text, char glyph, Action click, int top = 0, int bottom = 5,
        ButtonLook look = ButtonLook.Plain, string? tag = null)
    {
        var button = new FlatButton(t, look, text, glyph) { Margin = new Padding(0, top, 0, bottom), Tag = tag };
        button.Click += (_, _) => click();
        body.Controls.Add(button);
    }

    private void Line(string text, Font? font = null, Color? color = null, int top = 0) =>
        body.Controls.Add(new Label
        {
            Text = text, Font = font ?? Theme.Body, ForeColor = color ?? t.Text,
            AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, top, 0, 4),
        });

    /// <summary>A hairline rule: the site separates with lines, not boxes.</summary>
    private Control Rule(bool vertical = false) => vertical
        ? new Panel { Dock = DockStyle.Fill, BackColor = t.Border, Margin = Padding.Empty }
        : new Panel { Height = 1, Width = 560, BackColor = t.Border, Margin = Padding.Empty };
}

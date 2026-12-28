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
    private readonly Button settingsNav;
    /// <summary>"1.0.0", without the commit hash .NET appends.</summary>
    private static string Version => Application.ProductVersion.Split('+')[0];
    private string page = Pages[0];

    public MainWindow(TrayApp app)
    {
        this.app = app;
        settingsNav = NavButton("Settings");
        Text = "WGA Raid Hub Sync";
        Icon = Theme.Logo(SystemInformation.IconSize);
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(860, 560);
        MinimumSize = new Size(640, 420);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = t.Panel;
        ForeColor = t.Text;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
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

        var header = new Panel { Dock = DockStyle.Top, Height = 64, Padding = new Padding(24, 16, 16, 0) };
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
        body = new Panel { ForeColor = t.Text }; // The window's own color, so what inherits it compares equal.
        switch (page)
        {
            case "Overview": Overview(); break;
            case "Teams": Teams(); break;
            case "Game accounts": GameAccounts(); break;
            case "Uploads": Uploads(); break;
            case "Activity": Activity(); break;
            case "Settings": SettingsPage(); break;
        }

        // Most redraws are background work with nothing new for this page. Whatever is the same stays on screen
        // untouched, so it can't flicker; only the first difference and what's below it are replaced.
        var samePage = page == drawnPage;
        var same = samePage ? SameUpTo(shown.Controls, body.Controls) : 0;
        if (same < shown.Controls.Count || same < body.Controls.Count)
        {
            // The rebuilt part gets keyboard focus back on the same checkbox or button.
            var focused = ActiveControl as ButtonBase;
            var text = focused?.Text;
            var scrolled = shown.VerticalScroll.Value;
            shown.SuspendLayout();
            foreach (var old in shown.Controls.Cast<Control>().Skip(same).ToList()) old.Dispose();
            shown.Controls.AddRange([.. body.Controls.Cast<Control>().Skip(same)]);
            shown.ResumeLayout();
            shown.AutoScrollPosition = new Point(0, samePage ? scrolled : 0);
            if (focused is { IsDisposed: true }) shown.Controls.OfType<ButtonBase>().FirstOrDefault(c => c.Text == text)?.Focus();
        }
        body.Dispose();
        if (samePage) return;
        drawnPage = title.Text = page;
        foreach (Button button in nav.Controls) StyleNav(button);
        StyleNav(settingsNav);
    }

    /// <summary>How many controls from the top show the same thing. The ones on screen are read live, so a box just ticked counts as ticked.</summary>
    internal static int SameUpTo(Control.ControlCollection a, Control.ControlCollection b) =>
        a.Cast<Control>().Zip(b.Cast<Control>()).TakeWhile(p => Same(p.First, p.Second)).Count();

    private static bool Same(Control a, Control b) =>
        a.GetType() == b.GetType() && a.Text == b.Text && a.ForeColor == b.ForeColor && Equals(a.Tag, b.Tag)
        && Checked(a) == Checked(b) && a.Controls.Count == b.Controls.Count && SameUpTo(a.Controls, b.Controls) == a.Controls.Count;

    private static bool? Checked(Control c) => (c as CheckBox)?.Checked ?? (c as RadioButton)?.Checked;

    // Made once and restyled on each Render, so a click never disposes the button it came from.
    private Button NavButton(string name)
    {
        var button = new Button
        {
            Text = name, TextAlign = ContentAlignment.MiddleLeft, Width = 200, Height = 36,
            ImageAlign = ContentAlignment.MiddleLeft, TextImageRelation = TextImageRelation.ImageBeforeText,
            Margin = Padding.Empty, Padding = new Padding(12, 0, 0, 0),
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = t.NavSelected;
        // Teams are read fresh each time the page is opened.
        button.Click += (_, _) => { page = name; if (name is "Teams" or "Game accounts") _ = app.RefreshTeamsAsync(); Render(); };
        return button;
    }

    private void StyleNav(Button button)
    {
        var selected = button.Text == page;
        button.Font = selected ? Theme.Strong : Theme.Body;
        button.BackColor = selected ? t.NavSelected : t.Sidebar;
        button.ForeColor = selected ? t.Text : t.TextMuted;
        button.AccessibleDescription = selected ? "Current page" : null;
        var old = button.Image;
        button.Image = NavIcon(NavGlyphs[button.Text], button.ForeColor);
        old?.Dispose();
    }

    // Segoe MDL2 Assets ships with Windows 10 and 11: Home, People, Game, Upload, History, Settings.
    private static readonly Dictionary<string, char> NavGlyphs = new()
    {
        ["Overview"] = '', ["Teams"] = '', ["Game accounts"] = '',
        ["Uploads"] = '', ["Activity"] = '', ["Settings"] = '',
    };

    /// <summary>The page's icon in its text color, sized for the screen so it stays sharp when scaled.</summary>
    private Bitmap NavIcon(char glyph, Color color)
    {
        var size = LogicalToDeviceUnits(24);
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        // Plain anti-aliasing: ClearType on a see-through bitmap leaves dark fringes.
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe MDL2 Assets", LogicalToDeviceUnits(16), GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph.ToString(), font, brush, new RectangleF(0, 0, size, size), center);
        return bitmap;
    }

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
            LinkButton("Cancel linking", app.CancelLink);
        }
        else if (!app.IsLinked) LinkButton("Link to Raid Hub", () => _ = app.LinkAsync());
        if (app.Updating) Line("Downloading the update. Keep this window open: Sync closes and reopens by itself.", top: 12);
        else if (app.NewVersion is not null)
        {
            Line($"Version {app.NewVersion} is out.", Theme.Strong, top: 12);
            LinkButton("Update now", () => _ = app.UpdateAsync());
        }
        if (app.UpdateNote is not null) Line(app.UpdateNote, color: t.EmberText, top: 8);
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
        if (!app.TeamsLoading) LinkButton("Refresh", () => _ = app.RefreshTeamsAsync(), top: 16);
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
        var choose = new Button { Text = "Choose game folder...", AutoSize = true, Margin = new Padding(0, 8, 0, 16) };
        Plain(choose);
        choose.Click += (_, _) => app.ChooseFolder(this);
        body.Controls.Add(choose);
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
        var toggle = new Button
        {
            Text = $"{(showHidden ? "Hide" : "Show")} hidden accounts ({hiddenAccounts.Count})",
            AutoSize = true, Margin = new Padding(0, 16, 0, 8),
        };
        Plain(toggle);
        toggle.Click += (_, _) => { showHidden = !showHidden; Render(); };
        body.Controls.Add(toggle);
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
        if (hidden) row.Controls.Add(new Label { Text = account.Name, ForeColor = t.TextMuted, AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
        else
        {
            var box = new CheckBox
            {
                Text = account.Name, AutoSize = true, Margin = new Padding(0, 6, 8, 0),
                Checked = app.Settings.Accounts.Contains(account.Name),
            };
            box.CheckedChanged += (_, _) => app.SetAccount(account.Name, box.Checked);
            row.Controls.Add(box);
        }
        var button = new Button { Text = hidden ? "Unhide" : "Hide", AutoSize = true, Margin = Padding.Empty };
        Plain(button);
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
        LinkButton("Write now", () => _ = app.WritePriorityAsync(asked: true), top: 8);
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
            LinkButton("Unlink", app.Unlink);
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

        LinkButton("Open Sync's data folder", () =>
        {
            var folder = Path.GetDirectoryName(Settings.DefaultPath)!;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }, top: 16);
        LinkButton("Open Raid Hub", () => Process.Start(new ProcessStartInfo(TrayApp.SiteUrl) { UseShellExecute = true }));
    }

    private void Option(string text, bool on, Action<bool> set)
    {
        var box = new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        box.CheckedChanged += (_, _) => set(box.Checked);
        body.Controls.Add(box);
    }

    private void LinkButton(string text, Action click, int top = 0)
    {
        var button = new Button { Text = text, AutoSize = true, Margin = new Padding(0, top, 0, 8) };
        Plain(button);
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

    private void Plain(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = t.Panel;
        button.ForeColor = t.Text;
        button.Cursor = Cursors.Hand;
        button.FlatAppearance.BorderColor = t.BorderStrong;
        button.FlatAppearance.MouseOverBackColor = t.NavSelected;
    }
}

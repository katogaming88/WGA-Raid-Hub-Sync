using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Win32;

namespace Sync;

/// <summary>
/// Runs for as long as Sync does: the tray icon, the officer's picks, and the window when it's open.
/// Closing the window ends it too, unless the officer chose to keep it running in the tray.
/// </summary>
public sealed class TrayApp : ApplicationContext
{
    public const string SiteUrl = "https://katogaming88.github.io/WGA-Raid-Hub/";
    // The new app's link page lives here until cutover; switch to https://wgaraidhub.com then.
    // Overridable so a developer can point Sync at a local site.
    private static string AppUrl => Environment.GetEnvironmentVariable("WGA_SYNC_SITE_URL") ?? "https://wga-raid-hub-app.pages.dev";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WGA Raid Hub Sync";

    public Settings Settings { get; } = Settings.Load(Settings.DefaultPath);
    private readonly NotifyIcon tray;
    private MainWindow? window;

    // The setup program is tens of megabytes: longer than the site calls get.
    private readonly Update update = new(new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, Update.DefaultFolder);
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60 * 60 * 1000 };
    /// <summary>A newer Sync that can be installed, or null.</summary>
    public Version? NewVersion { get; private set; }
    public bool Updating { get; private set; }
    /// <summary>Why the last check or update didn't work.</summary>
    public string? UpdateNote { get; private set; }

    /// <summary>The game folder in use this session; null while the saved one isn't there.</summary>
    public string? Folder { get; private set; }
    private bool warnedSaveFailed;

    private readonly SyncApi api = new(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, SyncApi.DefaultUrl);
    private string? key = DeviceKey.Load(DeviceKey.DefaultPath);
    private CancellationTokenSource? linking;
    /// <summary>Why the last link attempt didn't finish, shown on Overview until the next one.</summary>
    public string? LinkNote { get; private set; }
    public bool IsLinked => key is not null;
    public bool Linking => linking is not null;

    /// <summary>The teams the site lists for this account, read fresh; null until read.</summary>
    public IReadOnlyList<Team>? Teams { get; private set; }
    public bool TeamsLoading { get; private set; }
    public bool TeamsFailed { get; private set; }
    /// <summary>The characters linked to this account on Raid Hub, read with the teams; empty until then.</summary>
    public IReadOnlyList<string> LinkedCharacters { get; private set; } = [];

    /// <summary>What the last write of priority data into the game did, shown on the Uploads page.</summary>
    public string? PriorityNote { get; private set; }
    public DateTime? PriorityAt { get; private set; }
    private bool writingPriority;
    // Write now was pressed and hasn't been answered yet; set during a write already running, that write answers it.
    private bool priorityAsked;
    private bool priorityFailed;
    private readonly GameUploader uploader;
    private readonly GameUploader lootUploader;
    // The game writes the saved file when you log out; this is how soon after that Sync notices.
    private readonly System.Windows.Forms.Timer uploadTimer = new() { Interval = 15 * 1000 };

    /// <summary>What the last check of each ticked game account's saved file did, for the Uploads page.</summary>
    public IReadOnlyDictionary<string, UploadStatus> UploadStatus => uploader.Status;
    /// <summary>The same for RCLootCouncil's loot history.</summary>
    public IReadOnlyDictionary<string, UploadStatus> LootStatus => lootUploader.Status;
    public DateTime? LastUploadUtc => Settings.LastUploadUtc;
    // The site's priority data changes now and then; this keeps the game's copy from going stale while Sync runs.
    private readonly System.Windows.Forms.Timer priorityTimer = new() { Interval = 30 * 60 * 1000 };

    /// <summary>A pick changed: the window redraws what it shows.</summary>
    public event Action? Changed;

    public TrayApp()
    {
        tray = new NotifyIcon
        {
            Icon = Theme.Logo(SystemInformation.SmallIconSize),
            Text = "WGA Raid Hub Sync",
            ContextMenuStrip = new ContextMenuStrip(),
            Visible = true,
        };
        tray.ContextMenuStrip.Opening += (_, e) =>
        {
            BuildMenu(tray.ContextMenuStrip);
            e.Cancel = false;
        };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenWindow(); };

        Settings.KeyRefused &= key is null; // A key that loads again clears the "refused" note.
        Folder = WowFolders.Normalize(Settings.WowFolder) ?? WowFolders.FindRetail();
        if (Folder is not null && !SameFolder(Folder, Settings.WowFolder))
        {
            // Ticks belong to the folder they were made in.
            Settings.Accounts.Clear();
            Settings.HiddenAccounts.Clear();
            Settings.WowFolder = Folder;
            Save();
        }

        // With nothing found, the saved folder and ticks are kept: the drive may just not be connected yet.
        if (!Settings.StartInTray) OpenWindow();
        else if (Folder is null)
            Note("Couldn't find World of Warcraft. Open Sync from this icon and choose its folder.");

        // Asking the site now is how a refused key shows up without the officer opening Teams.
        priorityTimer.Tick += (_, _) => _ = WritePriorityAsync();
        priorityTimer.Start();
        uploader = new GameUploader(api, Settings, () => key, () => Folder,
            unlinked: Refused, Save, () => Changed?.Invoke());
        lootUploader = new GameUploader(api, Settings, () => key, () => Folder,
            unlinked: Refused, Save, () => Changed?.Invoke(), kind: LootHistory.Kind(id => Teams?.FirstOrDefault(t => t.Id == id)?.Name));
        uploadTimer.Tick += (_, _) => _ = CheckUploadsAsync();
        uploadTimer.Start();
        _ = CheckUploadsAsync();
        updateTimer.Tick += (_, _) => _ = CheckForUpdateAsync();
        updateTimer.Start();
        _ = CheckForUpdateAsync();
        if (IsLinked) _ = RefreshThenWritePriorityAsync();
    }

    private async Task CheckForUpdateAsync()
    {
        if (Updating) return;
        var (newer, failed) = await update.CheckAsync(Application.ProductVersion.Split('+')[0], CancellationToken.None);
        UpdateNote = failed ? "Couldn't check for a new version." : null;
        // A failed check keeps what an earlier one found.
        if (!failed)
        {
            if (newer is not null && newer != NewVersion)
                Note($"Version {newer} is out. Open Sync to update.");
            NewVersion = newer;
        }
        Changed?.Invoke();
    }

    /// <summary>Downloads the new setup program, starts it and quits so it can replace Sync.</summary>
    public async Task UpdateAsync()
    {
        if (Updating || NewVersion is not { } version) return;
        Updating = true;
        UpdateNote = null;
        Changed?.Invoke();
        var setup = await update.DownloadAsync(version, CancellationToken.None);
        if (setup is not null && Update.Install(setup))
        {
            ExitThread();
            return;
        }
        Updating = false;
        UpdateNote = "The update didn't download or start. This version keeps working; try again.";
        Note(UpdateNote, ToolTipIcon.Warning);
        Changed?.Invoke();
    }

    // Windows paths ignore letter case: D:\WoW and d:\wow are one folder.
    private static bool SameFolder(string? a, string? b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Note(string text, ToolTipIcon icon = ToolTipIcon.Info) =>
        tray.ShowBalloonTip(10_000, "WGA Raid Hub Sync", text, icon);

    public void Save()
    {
        Changed?.Invoke();
        if (Settings.TrySave(Settings.DefaultPath) || warnedSaveFailed) return;
        warnedSaveFailed = true;
        Note("Couldn't save your settings. They'll reset when Sync closes.", ToolTipIcon.Warning);
    }

    /// <summary>What still stands between the officer and a working sync, most important first.</summary>
    internal static List<string> NeedsALook(string? folder, string? savedFolder, int accountsTicked,
        bool linked = true, bool keyRefused = false, int teamsTicked = 1)
    {
        List<string> items = [];
        if (!linked)
            items.Add(keyRefused
                ? "Signed out of Raid Hub. This computer was unlinked, or you're no longer on a loot council. Link it again."
                : "Link to Raid Hub to get started.");
        else if (teamsTicked == 0)
            items.Add("No teams ticked. Tick them under Teams.");
        if (folder is null)
            items.Add(savedFolder is not null
                ? $"Can't find the game folder ({savedFolder}). Connect its drive or choose another."
                : "Couldn't find World of Warcraft. Choose its folder under Game accounts.");
        else if (accountsTicked == 0)
            items.Add("No game accounts ticked. Tick them under Game accounts.");
        return items;
    }

    /// <summary>The one-line status in the tray menu and at the top of Overview.</summary>
    public string Status =>
        Linking ? "Waiting for you to approve in the browser"
        : !IsLinked ? (Settings.KeyRefused ? "Signed out of Raid Hub" : "Not linked to Raid Hub")
        : Folder is null ? "Game folder not found"
        : "Linked to Raid Hub";

    /// <summary>How many ticked teams the site still lists. Null until the list is read, and when it's empty (nothing to tick).</summary>
    public int? TeamsTicked => Teams is { Count: > 0 } teams ? teams.Count(t => Settings.Teams.Contains(t.Id)) : null;

    /// <summary>
    /// Opens the site's link page, waits for its one-time code on this PC, and swaps it for a device key.
    /// Cancel on the page, Cancel here, or ten minutes without an answer each end it with a note.
    /// </summary>
    public async Task LinkAsync()
    {
        if (Linking) return;
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        linking = cts;
        LinkNote = null;
        Changed?.Invoke();
        try
        {
            using var catcher = new LoopbackCatcher();
            var verifier = Link.NewVerifier();
            var url = Link.PageUrl(AppUrl, Environment.MachineName, "Windows", Link.Challenge(verifier), catcher.Port);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            var answer = await catcher.WaitAsync(cts.Token);
            if (answer.Code is null) LinkNote = "Link cancelled.";
            else
            {
                var result = await api.LinkAsync(answer.Code, verifier, cts.Token);
                if (result.Key is null) LinkNote = LinkFailure(result.Error);
                else if (DeviceKey.TrySave(DeviceKey.DefaultPath, result.Key))
                {
                    key = result.Key;
                    Settings.KeyRefused = false;
                    Save();
                }
                else LinkNote = "Linked, but the key couldn't be saved on this computer. Try again.";
            }
        }
        catch (OperationCanceledException)
        {
            LinkNote = "Link timed out or was cancelled. Try again.";
        }
        catch (Exception e) when (e is Win32Exception or SocketException)
        {
            LinkNote = "Couldn't open your browser. Try again.";
        }
        finally
        {
            linking = null;
            Changed?.Invoke(); // However it ended, the window stops saying "Waiting".
        }
        if (IsLinked) await RefreshThenWritePriorityAsync();
    }

    private async Task RefreshThenWritePriorityAsync()
    {
        await RefreshTeamsAsync();
        await WritePriorityAsync();
        await CheckUploadsAsync();
    }

    private async Task CheckUploadsAsync()
    {
        await uploader.CheckAsync();
        await lootUploader.CheckAsync();
    }

    internal static string LinkFailure(string? error) => error switch
    {
        "expired" => "That approval expired or was already used. Try again.",
        "wrong_secret" => "Linking failed. Try again.",
        _ => "Couldn't reach Raid Hub. Check your connection and try again.",
    };

    public void CancelLink() => linking?.Cancel();

    /// <summary>Forgets the key here. The device stays listed on the officer's profile until unlinked there too.</summary>
    public void Unlink()
    {
        Forget();
        Settings.KeyRefused = false;
        Save();
    }

    /// <summary>The site stopped accepting the key: it's dropped, and linking is offered again with the reason.</summary>
    private void Refused()
    {
        Forget();
        Settings.KeyRefused = true;
        Settings.AddActivity("Signed out of Raid Hub. This computer was unlinked, or you're no longer on a loot council.", DateTime.UtcNow);
        Save();
    }

    private void Forget()
    {
        DeviceKey.Delete(DeviceKey.DefaultPath);
        key = null;
        Teams = null;
        LinkedCharacters = [];
        LinkNote = null;
        PriorityNote = null;
        uploader?.Reset();
        lootUploader?.Reset();
        Settings.Teams.Clear();
        Settings.PriorityTeam = null;
    }

    /// <summary>Reads the teams fresh. A refused key means unlinked or demoted: it's dropped and linking offered again.</summary>
    public async Task RefreshTeamsAsync()
    {
        var used = key;
        if (used is null || TeamsLoading) return;
        TeamsLoading = true;
        TeamsFailed = false;
        Changed?.Invoke();
        var result = await api.TeamsAsync(used, CancellationToken.None);
        TeamsLoading = false;
        if (key != used)
        {
            // Unlinked or linked again while this was out: the answer is for a key that's gone, so it
            // neither refuses nor lists anything. A new key gets its own read.
            if (key is not null) await RefreshTeamsAsync();
            else Changed?.Invoke();
            return;
        }
        if (result.Refused)
        {
            Refused();
            return;
        }
        TeamsFailed = result.Teams is null;
        Teams = result.Teams ?? Teams;
        LinkedCharacters = result.Characters ?? LinkedCharacters;
        // A team the officer no longer sits on can't stay ticked.
        if (result.Teams is not null && Settings.Teams.RemoveAll(id => result.Teams.All(t => t.Id != id)) > 0) Save();
        else Changed?.Invoke();
    }

    public void SetTeam(long id, bool ticked)
    {
        Settings.Teams.Remove(id);
        if (ticked) Settings.Teams.Add(id);
        // The loot already sent went only to the teams ticked then; Raid Hub skips what the others already have.
        if (ticked) lootUploader.SendAgain();
        Save();
        _ = WritePriorityAsync();
        if (ticked) _ = CheckUploadsAsync();
    }

    /// <summary>The ticked team whose priority data goes into the game: the officer's pick, else the first ticked.</summary>
    public long? PriorityTeamId =>
        Settings.PriorityTeam is { } pick && Settings.Teams.Contains(pick) ? pick
        : Teams?.FirstOrDefault(t => Settings.Teams.Contains(t.Id))?.Id ?? Settings.Teams.Select(id => (long?)id).FirstOrDefault();

    /// <summary>The ticked teams, in the order the site lists them, for the "in the game" choice.</summary>
    public IReadOnlyList<Team> TickedTeams => Teams?.Where(t => Settings.Teams.Contains(t.Id)).ToList() ?? [];

    public void SetPriorityTeam(long id)
    {
        Settings.PriorityTeam = id;
        Save();
        _ = WritePriorityAsync();
    }

    /// <summary>
    /// Fetches the chosen team's priority data and writes it into the game as a data addon, for the main addon to read
    /// at the next login or /reload. The game keeps whatever it already has when the site can't be reached.
    /// Asked: the officer pressed Write now, so the Activity page lists the answer whatever it is.
    /// </summary>
    public async Task WritePriorityAsync(bool asked = false)
    {
        var used = key;
        if (used is null) return;
        priorityAsked |= asked;
        if (writingPriority) return;
        if (PriorityTeamId is not { } team) { SayPriority("Tick a team under Teams to put its priority data in the game.", list: false); return; }
        if (Folder is null) { SayPriority("Couldn't find World of Warcraft. Choose its folder under Game accounts.", list: false); return; }
        var name = Teams?.FirstOrDefault(t => t.Id == team)?.Name ?? "the team";

        writingPriority = true;
        string? note = null;
        var again = false;
        DataWrite? outcome = null; // Null when Raid Hub gave no data to write.
        try
        {
            var result = await api.ExportAsync(used, team, CancellationToken.None);
            if (key != used) return; // Unlinked or linked again while this was out.
            if (result.Failure == "unlinked")
            {
                Refused();
                return;
            }
            // Another team was picked while this was out: its own write found this one running and stopped.
            if (PriorityTeamId != team)
            {
                again = true;
                return;
            }
            DataWriteResult written = default;
            if (result.Failure is null)
            {
                written = DataAddon.Write(Path.Combine(Folder, "Interface", "AddOns"), result.Export!.Value);
                outcome = written.Outcome;
            }
            note = result.Failure switch
            {
                "forbidden" => $"You no longer have access to priority data for {name}. Pick another team, or ask for loot council access.",
                not null => "Couldn't reach Raid Hub. Your in-game priority data hasn't changed.",
                _ => Describe(written, name),
            };
        }
        finally
        {
            writingPriority = false;
            if (note is not null)
            {
                var list = WorthListing(outcome, repeated: note == PriorityNote, afterFailure: priorityFailed);
                priorityFailed = outcome is not (DataWrite.Written or DataWrite.Unchanged);
                SayPriority(note, list);
            }
            // A Write now pressed meanwhile is answered by the new team's write.
            if (again) await WritePriorityAsync();
            else priorityAsked = false;
        }
    }

    /// <summary>
    /// Whether a check nobody asked for goes on the Activity page: a write does, a failure does once and not every half
    /// hour, and "already up to date" only does after a failure, so the failure isn't the last word.
    /// </summary>
    internal static bool WorthListing(DataWrite? outcome, bool repeated, bool afterFailure) => outcome switch
    {
        DataWrite.Written => true,
        DataWrite.Unchanged => afterFailure,
        _ => !repeated,
    };

    private void SayPriority(string note, bool list)
    {
        PriorityNote = note;
        PriorityAt = DateTime.Now;
        list |= priorityAsked;
        priorityAsked = false;
        if (list)
        {
            Settings.AddActivity(note, DateTime.UtcNow);
            Save();
        }
        else Changed?.Invoke();
    }

    internal static string Describe(DataWriteResult result, string team) => result.Outcome switch
    {
        DataWrite.Written => $"Wrote priority data for {team} (revision {result.Revision}). It loads at your next login or /reload.",
        DataWrite.Unchanged => $"Priority data for {team} is already up to date (revision {result.Revision}).",
        DataWrite.Foreign => $"{result.Detail} wasn't made by Sync, so it was left alone. Move or delete it, then press Write now.",
        DataWrite.UnknownFormat => "This version of Sync can't read Raid Hub's priority data. Update Sync.",
        _ => $"Couldn't write priority data ({result.Detail}). Your in-game priority data hasn't changed.",
    };

    /// <summary>The game accounts in the folder, or null when it can't be read.</summary>
    public IReadOnlyList<GameAccount>? Accounts()
    {
        if (Folder is null) return [];
        try { return WowFolders.ListAccounts(Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The accounts not hidden; these are what the lists and Overview's count are about.</summary>
    internal static List<GameAccount> Visible(IEnumerable<GameAccount> accounts, IEnumerable<string> hidden) =>
        accounts.Where(a => !hidden.Contains(a.Name)).ToList();

    /// <summary>Hiding also unticks, so a hidden account never syncs.</summary>
    public void HideAccount(string name, bool hide)
    {
        Settings.HiddenAccounts.Remove(name);
        if (hide) { Settings.HiddenAccounts.Add(name); Settings.Accounts.Remove(name); }
        Save();
        _ = CheckUploadsAsync();
    }

    public void SetAccount(string name, bool ticked)
    {
        Settings.Accounts.Remove(name);
        if (ticked) Settings.Accounts.Add(name);
        Save();
        _ = CheckUploadsAsync();
    }

    public void OpenWindow()
    {
        if (window is { IsDisposed: false })
        {
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
            return;
        }
        window = new MainWindow(this);
        window.FormClosed += (_, e) =>
        {
            window = null;
            if (!Settings.CloseToTray)
            {
                // Not while Windows is shutting down: a message box would hold it up.
                if (Settings.TrayNoteShown && e.CloseReason == CloseReason.UserClosing)
                {
                    Settings.TrayNoteShown = false;
                    Save();
                    MessageBox.Show(
                        "Closing the window now quits Sync. Nothing is sent or updated until you open it again." +
                        Environment.NewLine + Environment.NewLine +
                        "To keep it running in the tray instead, change \"When I close the window\" in Settings.",
                        "WGA Raid Hub Sync", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    // The tray icon works while the message is open: they may have reopened Sync or picked the tray.
                    if (window is not null || Settings.CloseToTray) return;
                }
                ExitThread();
                return;
            }
            if (Settings.TrayNoteShown) return;
            Settings.TrayNoteShown = true;
            Save();
            Note("Sync is still running. Click its tray icon to open it (it may be under the ^ arrow).");
        };
        window.Show();
    }

    public void SetCloseToTray(bool on)
    {
        Settings.CloseToTray = on;
        // Picking "keep running" shows where Sync went on the next close; picking "quit" needs no message.
        Settings.TrayNoteShown = false;
        Save();
    }

    private void BuildMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var open = new ToolStripMenuItem("Open Sync", null, (_, _) => OpenWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripMenuItem(Status) { Enabled = false });
        if (NewVersion is not null)
            menu.Items.Add(new ToolStripMenuItem(Updating ? "Downloading the update..." : $"Update to {NewVersion}", null,
                (_, _) => _ = UpdateAsync()) { Enabled = !Updating });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => ExitThread());
    }

    public void ChooseFolder(IWin32Window owner)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose your World of Warcraft folder",
            UseDescriptionForTitle = true,
            InitialDirectory = Folder ?? "",
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return;

        var retail = WowFolders.Normalize(dialog.SelectedPath);
        if (retail is null)
        {
            MessageBox.Show(owner,
                "That isn't a World of Warcraft folder. Choose the one with Wow.exe in it " +
                "(usually World of Warcraft\\_retail_). Shortcuts aren't accepted.",
                "WGA Raid Hub Sync", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!SameFolder(retail, Settings.WowFolder)) { Settings.Accounts.Clear(); Settings.HiddenAccounts.Clear(); }
        Settings.WowFolder = Folder = retail;
        Save();
    }

    /// <summary>Whether Windows starts Sync at sign-in (the current user's Run key).</summary>
    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Application.ExecutablePath}\"");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }

    protected override void ExitThreadCore()
    {
        priorityTimer.Dispose();
        uploadTimer.Dispose();
        updateTimer.Dispose();
        window?.Dispose();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Win32;

namespace Sync;

/// <summary>
/// Runs for as long as Sync does: the tray icon, the officer's picks, and the window when it's open.
/// Closing the window leaves this running; Quit is the only way out.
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
            Settings.WowFolder = Folder;
            Save();
        }

        // With nothing found, the saved folder and ticks are kept: the drive may just not be connected yet.
        if (!Settings.StartInTray) OpenWindow();
        else if (Folder is null)
            Note("Couldn't find World of Warcraft. Click this icon to open Sync and choose its folder.");

        // Asking the site now is how a refused key shows up without the officer opening Teams.
        if (IsLinked) _ = RefreshTeamsAsync();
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
        Note("Couldn't save your choices. They work until Sync closes, then need picking again.", ToolTipIcon.Warning);
    }

    /// <summary>What still stands between the officer and a working sync, most important first.</summary>
    internal static List<string> NeedsALook(string? folder, string? savedFolder, int accountsTicked,
        bool linked = true, bool keyRefused = false, int teamsTicked = 1)
    {
        List<string> items = [];
        if (!linked)
            items.Add(keyRefused
                ? "Raid Hub no longer accepts this computer: it was unlinked, or you're no longer on a loot council. Link it again."
                : "Not linked to Raid Hub yet. Press Link to Raid Hub above.");
        else if (teamsTicked == 0)
            items.Add("No teams ticked. Tick the ones to sync under Teams.");
        if (folder is null)
            items.Add(savedFolder is not null
                ? $"The game folder isn't there: {savedFolder}. Connect its drive, or choose another."
                : "World of Warcraft wasn't found. Choose its folder under Game accounts.");
        else if (accountsTicked == 0)
            items.Add("No game accounts ticked. Tick the ones to sync under Game accounts.");
        return items;
    }

    /// <summary>The one-line status in the tray menu and at the top of Overview.</summary>
    public string Status =>
        Linking ? "Waiting for you to approve in the browser"
        : !IsLinked ? (Settings.KeyRefused ? "Raid Hub refused this link: link again" : "Not linked to Raid Hub")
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
                else LinkNote = "Linked, but Sync couldn't store the key on this computer. Try again.";
            }
        }
        catch (OperationCanceledException)
        {
            LinkNote = "Link cancelled, or no answer came from the browser. Try again.";
        }
        catch (Exception e) when (e is Win32Exception or SocketException)
        {
            LinkNote = "Couldn't open your browser to link. Try again.";
        }
        finally
        {
            linking = null;
            Changed?.Invoke(); // However it ended, the window stops saying "Waiting".
        }
        if (IsLinked) await RefreshTeamsAsync();
    }

    internal static string LinkFailure(string? error) => error switch
    {
        "expired" => "That approval expired or was already used. Try again.",
        "wrong_secret" => "The approval didn't match this link attempt. Try again.",
        _ => "Couldn't reach Raid Hub. Check your internet and try again.",
    };

    public void CancelLink() => linking?.Cancel();

    /// <summary>Forgets the key here. The device stays listed on the officer's profile until unlinked there too.</summary>
    public void Unlink()
    {
        Forget();
        Settings.KeyRefused = false;
        Save();
    }

    private void Forget()
    {
        DeviceKey.Delete(DeviceKey.DefaultPath);
        key = null;
        Teams = null;
        LinkNote = null;
        Settings.Teams.Clear();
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
            Forget();
            Settings.KeyRefused = true;
            Save();
            return;
        }
        TeamsFailed = result.Teams is null;
        Teams = result.Teams ?? Teams;
        // A team the officer no longer sits on can't stay ticked.
        if (result.Teams is not null && Settings.Teams.RemoveAll(id => result.Teams.All(t => t.Id != id)) > 0) Save();
        else Changed?.Invoke();
    }

    public void SetTeam(long id, bool ticked)
    {
        Settings.Teams.Remove(id);
        if (ticked) Settings.Teams.Add(id);
        Save();
    }

    /// <summary>The game accounts in the folder, or null when it can't be read.</summary>
    public IReadOnlyList<GameAccount>? Accounts()
    {
        if (Folder is null) return [];
        try { return WowFolders.ListAccounts(Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void SetAccount(string name, bool ticked)
    {
        Settings.Accounts.Remove(name);
        if (ticked) Settings.Accounts.Add(name);
        Save();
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
        window.FormClosed += (_, _) =>
        {
            window = null;
            if (Settings.TrayNoteShown) return;
            Settings.TrayNoteShown = true;
            Save();
            Note("Sync is still running. Open it again from this icon (it may be under the ^ arrow).");
        };
        window.Show();
    }

    private void BuildMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var open = new ToolStripMenuItem("Open Sync", null, (_, _) => OpenWindow());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripMenuItem(Status) { Enabled = false });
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
                "That isn't a World of Warcraft folder. Choose the folder with Wow.exe in it " +
                "(usually World of Warcraft\\_retail_). Shortcuts and links to other folders aren't accepted.",
                "WGA Raid Hub Sync", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!SameFolder(retail, Settings.WowFolder)) Settings.Accounts.Clear();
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
        window?.Dispose();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }
}

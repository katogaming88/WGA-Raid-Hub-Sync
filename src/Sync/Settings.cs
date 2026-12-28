using System.Text.Json;

namespace Sync;

/// <summary>One thing Sync did or couldn't do, for the Activity page.</summary>
public sealed record ActivityEntry(DateTime AtUtc, string Text);

/// <summary>What the officer picked, kept between runs. Never holds the device key.</summary>
public sealed class Settings
{
    public string? WowFolder { get; set; }
    public List<string> Accounts { get; set; } = [];
    /// <summary>Game accounts the officer hid (an old or alt account never played). Hidden ones are never ticked or counted.</summary>
    public List<string> HiddenAccounts { get; set; } = [];
    /// <summary>Ids of the teams ticked to sync, from the site's list of the officer's teams.</summary>
    public List<long> Teams { get; set; } = [];
    /// <summary>
    /// The one team whose priority data goes into the game (the main addon keeps one dataset). Falls back to the first
    /// ticked team when this isn't ticked, or isn't set.
    /// </summary>
    public long? PriorityTeam { get; set; }
    /// <summary>Per ticked game account, the saved file's modified time (UTC ticks) when it was last uploaded.</summary>
    public Dictionary<string, long> Uploaded { get; set; } = [];
    /// <summary>Per ticked game account, RCLootCouncil's saved file's modified time (UTC ticks) when its loot was last sent.</summary>
    public Dictionary<string, long> LootUploaded { get; set; } = [];
    /// <summary>When any saved file was last uploaded, for Overview.</summary>
    public DateTime? LastUploadUtc { get; set; }
    /// <summary>What Sync did lately, newest first, for the Activity page.</summary>
    public List<ActivityEntry> Activity { get; set; } = [];
    public const int ActivityKept = 50;
    /// <summary>The site stopped accepting the device key, so linking is offered again with a note why.</summary>
    public bool KeyRefused { get; set; }
    /// <summary>Off by default: Sync is a window first. On, it starts quietly with only the tray icon.</summary>
    public bool StartInTray { get; set; }
    /// <summary>Off by default: closing the window quits Sync. On, it keeps running with only the tray icon.</summary>
    public bool CloseToTray { get; set; }
    /// <summary>
    /// The officer was told that closing the window leaves Sync running, so that note shows once. Already set while closing
    /// quits, it means they knew Sync from before quitting was the default, and are told once that it changed.
    /// </summary>
    public bool TrayNoteShown { get; set; }

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WGA Raid Hub Sync", "settings.json");

    public static Settings Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new();
            settings.Accounts ??= [];
            settings.HiddenAccounts ??= [];
            settings.Teams ??= [];
            settings.Uploaded ??= [];
            settings.LootUploaded ??= [];
            settings.Activity = settings.Activity?.Where(e => e is not null).ToList() ?? [];
            return settings;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or unreadable: start fresh; the officer just picks again.
            return new();
        }
    }

    /// <summary>Puts one line at the top of the Activity page and drops the oldest past the limit. The caller saves.</summary>
    public void AddActivity(string text, DateTime utc)
    {
        Activity.Insert(0, new(utc, text));
        if (Activity.Count > ActivityKept) Activity.RemoveRange(ActivityKept, Activity.Count - ActivityKept);
    }

    /// <summary>False when the file can't be written (disk full, folder blocked).</summary>
    public bool TrySave(string path)
    {
        // Written beside the real file and swapped in, so a failed write leaves the old one whole.
        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception) { /* best effort */ }
            return false;
        }
    }
}

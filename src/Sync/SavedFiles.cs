using System.Text.Json.Nodes;

namespace Sync;

internal enum SavedFileState { NothingNew, StillChanging, WaitingToRetry, Ready }

/// <summary>Where the addon's saved file is, when it is ready to send, and what is sent from it.</summary>
internal static class SavedFiles
{
    // ponytail: the game names the saved file for the addon, so this follows the addon's rename (#63).
    public const string FileName = "RCLootCouncil_PriorityLoot.lua";

    /// <summary>The game writes the file at logout or /reload; this long without a change means it has finished.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);

    /// <summary>The upload endpoint refuses more than this, so a file that makes more is not retried.</summary>
    public const int MaxFileBytes = 20 * 1024 * 1024;

    public static readonly SavedKind Kind = new("Addon data", FileName, MaxFileBytes, s => s.Uploaded,
        (api, k, _, variables, _) => GameUploader.SendGameData(api, k, variables));

    /// <summary>
    /// Whether the file should be sent now. A file already sent (its modified time is no newer), one the game is
    /// still writing, and one whose last try failed and is waiting to be retried are all left for later.
    /// </summary>
    public static SavedFileState Check(DateTime modifiedUtc, long uploadedTicks, DateTime nowUtc, DateTime? retryAfterUtc)
    {
        if (modifiedUtc.Ticks <= uploadedTicks) return SavedFileState.NothingNew;
        if (nowUtc - modifiedUtc < Quiet) return SavedFileState.StillChanging;
        if (retryAfterUtc is { } retry && nowUtc < retry) return SavedFileState.WaitingToRetry;
        return SavedFileState.Ready;
    }

    /// <summary>How long to wait after the nth failed try: a minute, two, five, then every fifteen.</summary>
    public static TimeSpan Backoff(int failures) => failures switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(2),
        3 => TimeSpan.FromMinutes(5),
        _ => TimeSpan.FromMinutes(15),
    };

    /// <summary>
    /// What the site's upload takes, as the addon keeps it: its own characters and the copies guildmates shared.
    /// Null when the file holds neither (the addon hasn't recorded anything yet).
    /// </summary>
    public static JsonObject? Payload(Dictionary<string, JsonNode?> variables)
    {
        if (!variables.TryGetValue("RCPL_DB", out var db) || db is not JsonObject root) return null;
        var characters = root["characters"] as JsonObject;
        var guildData = root["guildData"] as JsonObject;
        if (characters is not { Count: > 0 } && guildData is not { Count: > 0 }) return null;
        return new JsonObject
        {
            ["characters"] = characters?.DeepClone() ?? new JsonObject(),
            ["guildData"] = guildData?.DeepClone() ?? new JsonObject(),
        };
    }
}

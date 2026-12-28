using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sync;

/// <summary>RCLootCouncil's saved loot history, turned into the rows its JSON export gives (WGA-Raid-Hub #2006).</summary>
internal static partial class LootHistory
{
    public const string FileName = "RCLootCouncil.lua";

    /// <summary>
    /// How far back each upload reaches. Raid Hub skips what it already has, so the same nights going up again is
    /// harmless; older nights came in by paste before Sync, or from another officer's Sync.
    /// </summary>
    public const int Days = 14;

    [GeneratedRegex(@"item:[\d:-]+")]
    private static partial Regex ItemString();

    [GeneratedRegex(@"\|h\[(.*?)\]\|h")]
    private static partial Regex ItemName();

    /// <summary>
    /// Every award on or after <paramref name="since"/> (RCLootCouncil's own date, the raid's local day), across all of
    /// the file's realms. RCLootCouncil keeps them under faction-realm, then the winner's Name-Realm, then a list.
    /// </summary>
    public static JsonArray Rows(Dictionary<string, JsonNode?> variables, DateTime since)
    {
        var rows = new JsonArray();
        if (!variables.TryGetValue("RCLootCouncilLootDB", out var db) || db?["factionrealm"] is not JsonObject realms) return rows;
        foreach (var (_, players) in realms)
        {
            if (players is not JsonObject byPlayer) continue;
            foreach (var (player, list) in byPlayer)
                foreach (var entry in Entries(list))
                    if (Row(player, entry, since) is { } row) rows.Add(row);
        }
        return rows;
    }

    // A list with a gap in it reads as an object keyed "1", "3", ...: either way, its values.
    private static IEnumerable<JsonObject> Entries(JsonNode? list) => list switch
    {
        JsonArray a => a.OfType<JsonObject>(),
        JsonObject o => o.Select(kv => kv.Value).OfType<JsonObject>(),
        _ => [],
    };

    private static JsonObject? Row(string player, JsonObject entry, DateTime since)
    {
        var id = Text(entry, "id");
        var date = Text(entry, "date");
        if (id is null || date is null) return null;
        if (!DateTime.TryParseExact(date, "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day < since.Date)
            return null;
        var link = Text(entry, "lootWon") ?? "";
        var itemString = ItemString().Match(link).Value;
        var row = new JsonObject
        {
            ["player"] = player,
            ["id"] = id,
            ["date"] = date,
            ["time"] = Text(entry, "time"),
            ["itemName"] = ItemName().Match(link) is { Success: true } m ? m.Groups[1].Value : null,
            ["itemString"] = itemString == "" ? null : itemString,
            ["itemID"] = itemString.Split(':') is [_, var itemId, ..] && itemId != "" ? itemId : null,
            ["boss"] = Text(entry, "boss"),
            ["instance"] = Text(entry, "instance"),
            ["response"] = Text(entry, "response"),
        };
        return row;
    }

    /// <summary>The loot history's kind; teamName names a team that turns it down (null when not known).</summary>
    public static SavedKind Kind(Func<long, string?> teamName) => new("Loot history", FileName, 64 * 1024 * 1024, s => s.LootUploaded,
        (api, k, settings, variables, now) => SendAsync(api, k, settings, variables, now, teamName));

    /// <summary>
    /// The last <see cref="Days"/> days of awards, to every ticked team. Each team keeps only its own roster's entries,
    /// so one officer on two teams sends both teams' nights without sorting them here.
    /// </summary>
    internal static async Task<Sent> SendAsync(SyncApi api, string k, Settings settings, Dictionary<string, JsonNode?> variables, DateTime nowUtc,
        Func<long, string?> teamName)
    {
        var rows = Rows(variables, nowUtc.ToLocalTime().Date.AddDays(-Days));
        if (rows.Count == 0) return new(null, $"No loot in the last {Days} days.");
        if (settings.Teams.Count == 0) return new("rejected", "Tick a team under Teams to send loot.");
        // One line per team, so an officer on two teams sees which nights went where.
        var lines = new List<string>();
        var addedLines = new List<string>();
        var turnedDown = false;
        foreach (var team in settings.Teams.ToList())
        {
            var result = await api.LootAsync(k, team, rows, CancellationToken.None);
            var name = teamName(team) ?? "One of your teams";
            switch (result.Failure)
            {
                case null:
                    lines.Add(result.Inserted > 0
                        ? $"{name}: added {result.Inserted} loot entr{(result.Inserted == 1 ? "y" : "ies")}."
                        : $"{name}: nothing new.");
                    if (result.Inserted > 0) addedLines.Add(lines[^1]);
                    break;
                case "forbidden":
                    lines.Add($"{name}: not sent. Only the team leader can import loot there.");
                    turnedDown = true;
                    break;
                case "unlinked": return new("unlinked", "");
                case "rejected": return Partly("rejected", "Raid Hub rejected the loot history. Will try again after the next save.");
                // A team that went through is sent again with the rest; Raid Hub skips what it already has.
                default: return Partly("unreachable", "Couldn't reach Raid Hub.");
            }
        }
        return new(null, string.Join(Environment.NewLine, lines), Added: addedLines.Count > 0, Problem: turnedDown);

        // What went in before it failed is said now: the next try finds it already there.
        Sent Partly(string failure, string text) =>
            new(failure, string.Join(Environment.NewLine, [.. addedLines, text]), Added: addedLines.Count > 0);
    }

    private static string? Text(JsonObject entry, string key) =>
        entry[key] is JsonValue v && v.TryGetValue<string>(out var s) && s != "" ? s : null;
}

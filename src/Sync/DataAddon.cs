using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sync;

internal enum DataWrite { Written, Unchanged, Foreign, UnknownFormat, Failed }

/// <summary>What happened to the data addon. Detail names the file or folder when something was refused.</summary>
internal readonly record struct DataWriteResult(DataWrite Outcome, int Revision = 0, string? Detail = null);

/// <summary>
/// Writes a team's priority export into the game as a small generated addon, WGA_RaidHub_Data, which the main
/// addon reads at the next login or /reload (addon #61). The two files it writes carry a marker, and Sync only
/// ever overwrites a file carrying it, so nothing an officer or another addon put there is touched.
/// The contract with the main addon (Modules/dataImport.lua): the Lua file sets one global,
/// WGA_RaidHub_Data = { revision, generatedAt (epoch seconds), data = { players, priority, statusLabels, team, sims } }.
/// </summary>
internal static partial class DataAddon
{
    public const string Folder = "WGA_RaidHub_Data";
    private const string LuaName = "Data.lua";
    private const string TocName = Folder + ".toc";
    private const string TocMarker = "## X-WGA-Sync: generated";
    private const string HeaderStart = "-- WGA Raid Hub Sync data file: revision ";
    private const string BeginData = "-- begin data";
    private const string EndData = "-- end data";
    // The main addon shows how old its last import is (yellow after a day, a red warning after three). An unchanged
    // file would never be re-imported, so the age would grow although the data is current: a file older than this is
    // rewritten with a new time even when the data is the same (Kat, 2026-12-02).
    private static readonly long RefreshAfterSeconds = (long)TimeSpan.FromHours(12).TotalSeconds;
    // ponytail: used only when the main addon's own .toc can't be read; update with the main addon's TOC each patch.
    private const string DefaultInterface = "120100, 120105, 120107";

    [GeneratedRegex(@"^-- WGA Raid Hub Sync data file: revision (\d+) hash ([0-9a-f]{64})$")]
    private static partial Regex HeaderPattern();

    [GeneratedRegex(@"^generatedAt = (\d+),$", RegexOptions.Multiline)]
    private static partial Regex GeneratedAtPattern();

    [GeneratedRegex(@"^## Interface:\s*([0-9][0-9, ]*)\s*$", RegexOptions.Multiline)]
    private static partial Regex InterfacePattern();

    // -- Merge and Lua ---------------------------------------------------------------------------

    /// <summary>
    /// The export carries one part per track (Hero, Myth), each in the shape /rcpl import takes. The addon holds one
    /// dataset, so they are joined: players are the same in both, and each item keeps its H keys and its M keys.
    /// Sim gains differ by difficulty, so they stay apart, as sims.H and sims.M (RCPL #65).
    /// </summary>
    internal static JsonObject Merge(JsonElement export)
    {
        var players = new JsonObject();
        var priority = new JsonObject();
        var sims = new JsonObject();
        JsonNode? labels = null, team = null;
        var tracks = export.GetProperty("tracks");
        foreach (var track in new[] { "Hero", "Myth" })
        {
            if (!tracks.TryGetProperty(track, out var part) || part.ValueKind != JsonValueKind.Object) continue;
            if (part.TryGetProperty("players", out var p) && p.ValueKind == JsonValueKind.Object)
                foreach (var player in p.EnumerateObject())
                    players[player.Name] ??= JsonNode.Parse(player.Value.GetRawText());
            if (part.TryGetProperty("priority", out var items) && items.ValueKind == JsonValueKind.Object)
                foreach (var item in items.EnumerateObject())
                {
                    if (item.Value.ValueKind != JsonValueKind.Object) continue;
                    if (priority[item.Name] is not JsonObject target) priority[item.Name] = target = new JsonObject();
                    foreach (var key in item.Value.EnumerateObject()) target[key.Name] = JsonNode.Parse(key.Value.GetRawText());
                }
            if (part.TryGetProperty("sims", out var s) && s.ValueKind == JsonValueKind.Object)
                sims[track[..1]] = JsonNode.Parse(s.GetRawText());
            if (labels is null && part.TryGetProperty("statusLabels", out var l) && l.ValueKind == JsonValueKind.Object)
                labels = JsonNode.Parse(l.GetRawText());
            // Which team the data is for (RCPL #99): the addon keeps each team's data apart by it.
            if (team is null && part.TryGetProperty("team", out var t) && t.ValueKind == JsonValueKind.Object)
                team = JsonNode.Parse(t.GetRawText());
        }
        var data = new JsonObject { ["players"] = players, ["priority"] = priority };
        if (labels is not null) data["statusLabels"] = labels;
        if (team is not null) data["team"] = team;
        if (sims.Count > 0) data["sims"] = sims;
        return data;
    }

    /// <summary>Lua source for a JSON value: ASCII only, keys in a fixed order so the same data always hashes the same.</summary>
    internal static string ToLua(JsonNode? node)
    {
        var sb = new StringBuilder();
        Append(node, sb);
        return sb.ToString();
    }

    private static void Append(JsonNode? node, StringBuilder sb)
    {
        switch (node)
        {
            case JsonObject o:
                sb.Append('{');
                foreach (var (key, value) in o.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    if (value is null) continue; // nil in Lua is "not there"
                    sb.Append('[').Append(Quote(key)).Append("]=");
                    Append(value, sb);
                    sb.Append(',');
                }
                sb.Append('}');
                break;
            case JsonArray a:
                sb.Append('{');
                foreach (var value in a) { Append(value, sb); sb.Append(','); }
                sb.Append('}');
                break;
            case JsonValue v:
                switch (v.GetValueKind())
                {
                    case JsonValueKind.String: sb.Append(Quote(v.GetValue<string>())); break;
                    case JsonValueKind.True: sb.Append("true"); break;
                    case JsonValueKind.False: sb.Append("false"); break;
                    default: sb.Append(v.ToJsonString()); break; // a number, as written
                }
                break;
            default:
                sb.Append("false"); // a null inside an array: nil would leave a hole
                break;
        }
    }

    /// <summary>A Lua string. Every byte outside printable ASCII is a three-digit decimal escape, so the file stays ASCII (the game reads it as UTF-8, so "i" with an acute comes back as itself).</summary>
    private static string Quote(string text)
    {
        var sb = new StringBuilder("\"");
        foreach (var b in Encoding.UTF8.GetBytes(text))
            if (b == '"') sb.Append("\\\"");
            else if (b == '\\') sb.Append("\\\\");
            else if (b is >= 0x20 and < 0x7F) sb.Append((char)b);
            else sb.Append('\\').Append(b.ToString("D3", CultureInfo.InvariantCulture));
        return sb.Append('"').ToString();
    }

    private static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // -- Writing ---------------------------------------------------------------------------------

    /// <summary>
    /// Writes the export to Interface\AddOns\WGA_RaidHub_Data. Never touches a file it didn't write, writes each file
    /// to a temporary one and swaps it in, and does nothing when the data and the files are already right. The game
    /// reads the files at the next login or /reload.
    /// </summary>
    public static DataWriteResult Write(string addonsDir, JsonElement export)
    {
        long generatedAt;
        JsonObject data;
        try
        {
            if (export.GetProperty("formatVersion").GetInt32() != 1) return new(DataWrite.UnknownFormat);
            generatedAt = DateTimeOffset.Parse(export.GetProperty("writtenAt").GetString()!, CultureInfo.InvariantCulture).ToUnixTimeSeconds();
            data = Merge(export);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or JsonException)
        {
            return new(DataWrite.UnknownFormat);
        }
        var dataLua = ToLua(data);
        var hash = Sha256(dataLua);
        var interfaceLine = InterfaceFor(addonsDir);

        try
        {
            if (!Directory.Exists(addonsDir) || IsLink(addonsDir)) return new(DataWrite.Failed, Detail: addonsDir);
            var dir = Path.Combine(addonsDir, Folder);
            var luaPath = Path.Combine(dir, LuaName);
            var tocPath = Path.Combine(dir, TocName);
            if (Directory.Exists(dir) && IsLink(dir)) return new(DataWrite.Foreign, Detail: dir);
            if (File.Exists(dir)) return new(DataWrite.Foreign, Detail: dir);

            // Anything at either path that Sync didn't write is left alone, and nothing is written at all.
            var existing = File.Exists(luaPath) ? ReadOurLua(luaPath) : null;
            if (File.Exists(luaPath) && existing is null) return new(DataWrite.Foreign, Detail: luaPath);
            var toc = File.Exists(tocPath) ? File.ReadAllText(tocPath) : null;
            if (toc is not null && !toc.Contains(TocMarker, StringComparison.Ordinal)) return new(DataWrite.Foreign, Detail: tocPath);

            var wantedToc = TocText(interfaceLine);
            var revision = existing is { Revision: var r } ? r + 1 : 1;
            if (existing is { Intact: true } e && e.Hash == hash && toc == wantedToc && generatedAt - e.GeneratedAt < RefreshAfterSeconds)
                return new(DataWrite.Unchanged, e.Revision);

            Directory.CreateDirectory(dir);
            WriteAtomic(luaPath, LuaText(revision, generatedAt, dataLua, hash));
            WriteAtomic(tocPath, wantedToc);
            return new(DataWrite.Written, revision);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(DataWrite.Failed, Detail: e.Message);
        }
    }

    private static string LuaText(int revision, long generatedAt, string dataLua, string hash)
    {
        return $"{HeaderStart}{revision} hash {hash}\n" +
               "-- Written by WGA Raid Hub Sync. Sync replaces this file; edits are lost.\n" +
               $"WGA_RaidHub_Data = {{\nrevision = {revision},\ngeneratedAt = {generatedAt},\ndata =\n{BeginData}\n{dataLua}\n{EndData}\n}}\n";
    }

    private static string TocText(string interfaceLine) =>
        $"## Interface: {interfaceLine}\n## Title: WGA Raid Hub Data\n" +
        "## Notes: Priority data written by WGA Raid Hub Sync. Do not edit; Sync replaces it.\n" +
        $"## Author: WGA Raid Hub Sync\n{TocMarker}\n\n{LuaName}\n";

    private readonly record struct OurLua(int Revision, string Hash, bool Intact, long GeneratedAt);

    /// <summary>Null when the file doesn't start with Sync's header. Intact is false when the data under it was edited.</summary>
    private static OurLua? ReadOurLua(string path)
    {
        var text = File.ReadAllText(path);
        var firstEnd = text.IndexOf('\n');
        var match = HeaderPattern().Match(firstEnd < 0 ? text : text[..firstEnd].TrimEnd('\r'));
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var revision)) return null;
        var hash = match.Groups[2].Value;
        var begin = text.IndexOf(BeginData + "\n", StringComparison.Ordinal);
        var end = text.LastIndexOf("\n" + EndData, StringComparison.Ordinal);
        var intact = begin >= 0 && end > begin && Sha256(text[(begin + BeginData.Length + 1)..end]) == hash;
        var at = GeneratedAtPattern().Match(text);
        return new(revision, hash, intact, at.Success && long.TryParse(at.Groups[1].Value, out var seconds) ? seconds : 0);
    }

    /// <summary>The main addon's own supported game versions, so this one never loads as "out of date" before it does.</summary>
    private static string InterfaceFor(string addonsDir)
    {
        try
        {
            var path = Path.Combine(addonsDir, "RCLootCouncil_PriorityLoot", "RCLootCouncil_PriorityLoot.toc");
            if (File.Exists(path) && InterfacePattern().Match(File.ReadAllText(path)) is { Success: true } m)
                return m.Groups[1].Value.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return DefaultInterface;
    }

    private static bool IsLink(string path) => new FileInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);

    // Written beside the real file and swapped in, so a failed write leaves the old one whole.
    private static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception) { /* best effort */ }
            throw;
        }
    }
}

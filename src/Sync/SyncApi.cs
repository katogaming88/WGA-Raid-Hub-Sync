using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Sync;

/// <summary>A team where the linked account is on the loot council.</summary>
public sealed record Team(long Id, string Name);

/// <summary>Key set on success; otherwise the site's reason ("expired", "wrong_secret") or "unreachable".</summary>
internal readonly record struct LinkResult(string? Key, string? Error);

/// <summary>
/// Teams on success; Refused when the site no longer accepts the key; both empty when the site can't be reached.
/// Characters is the "Name-Realm" of each one linked to this account on Raid Hub, or null when the site didn't send them.
/// </summary>
internal readonly record struct TeamsResult(IReadOnlyList<Team>? Teams, bool Refused, IReadOnlyList<string>? Characters = null);

/// <summary>The export on success; otherwise "unlinked" (the site no longer accepts the key), "forbidden" (not this team's loot council) or "unreachable".</summary>
internal readonly record struct ExportResult(JsonElement? Export, string? Failure);

/// <summary>
/// What the site did with an upload: the characters it wrote and the ones it refused. Otherwise "unlinked" (the site no
/// longer accepts the key), "too_large" or "rejected" (don't retry until the file changes) or "unreachable" (retry).
/// </summary>
internal readonly record struct UploadResult(IReadOnlyList<string>? Written, IReadOnlyList<string>? Refused, string? Failure);

/// <summary>
/// How many of one team's loot entries Raid Hub added. Otherwise "unlinked", "forbidden"
/// (not this team's loot council, or its Loot Import is set to the leader only), "rejected" or "unreachable".
/// </summary>
internal readonly record struct LootResult(int Inserted, string? Failure);

/// <summary>The site's `sync` Edge Function (WGA-Raid-Hub #1452). Never logs the key or the code.</summary>
internal sealed class SyncApi(HttpClient http, string url)
{
    // Overridable so a developer can point Sync at the local stack.
    public static string DefaultUrl => Environment.GetEnvironmentVariable("WGA_SYNC_API_URL")
        ?? "https://kxgjqnpwfklbgrxdgmmv.supabase.co/functions/v1/sync";

    public async Task<LinkResult> LinkAsync(string code, string verifier, CancellationToken ct)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(url, new { action = "link", code, verifier }, ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (response.IsSuccessStatusCode && body.TryGetProperty("key", out var key) && key.GetString() is { Length: > 0 } k)
                return new(k, null);
            return new(null, body.TryGetProperty("error", out var e) ? e.GetString() : "unreachable");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or NotSupportedException)
        {
            return new(null, "unreachable");
        }
    }

    /// <summary>The addon's saved characters and shared copies (WGA-Raid-Hub #1998), for the site to file by the week.</summary>
    public async Task<UploadResult> UploadAsync(string key, System.Text.Json.Nodes.JsonObject data, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { action = "upload", data }) };
            request.Headers.Add("X-Sync-Key", key);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new(null, null, "unlinked");
            if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge) return new(null, null, "too_large");
            if (response.StatusCode == HttpStatusCode.BadRequest) return new(null, null, "rejected");
            if (!response.IsSuccessStatusCode) return new(null, null, "unreachable");
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return new(Names(body, "written"), Names(body, "refused"), null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException or NotSupportedException)
        {
            return new(null, null, "unreachable");
        }
    }

    /// <summary>RCLootCouncil's loot history for one team (WGA-Raid-Hub #2006): the site keeps the roster's entries, once each.</summary>
    public async Task<LootResult> LootAsync(string key, long teamId, System.Text.Json.Nodes.JsonArray rows, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { action = "loot", teamId, rows }) };
            request.Headers.Add("X-Sync-Key", key);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new(0, "unlinked");
            if (response.StatusCode == HttpStatusCode.Forbidden) return new(0, "forbidden");
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge) return new(0, "rejected");
            if (!response.IsSuccessStatusCode) return new(0, "unreachable");
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return new(Count(body, "inserted"), null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException or NotSupportedException)
        {
            return new(0, "unreachable");
        }
    }

    private static int Count(JsonElement body, string property) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(property, out var n) && n.TryGetInt32(out var i) ? i : 0;

    private static List<string> Names(JsonElement body, string property) =>
        body.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!).ToList()
            : [];

    /// <summary>A team's priority data (WGA-Raid-Hub #1996): both tracks, a format version and when it was written.</summary>
    public async Task<ExportResult> ExportAsync(string key, long teamId, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { action = "export", teamId }) };
            request.Headers.Add("X-Sync-Key", key);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new(null, "unlinked");
            if (response.StatusCode == HttpStatusCode.Forbidden) return new(null, "forbidden");
            if (!response.IsSuccessStatusCode) return new(null, "unreachable");
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return body.ValueKind == JsonValueKind.Object ? new(body, null) : new(null, "unreachable");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or NotSupportedException)
        {
            return new(null, "unreachable");
        }
    }

    public async Task<TeamsResult> TeamsAsync(string key, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { action = "teams" }) };
            request.Headers.Add("X-Sync-Key", key);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new(null, Refused: true);
            if (!response.IsSuccessStatusCode) return new(null, false);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var teams = body.GetProperty("teams").EnumerateArray()
                .Select(t => new Team(t.GetProperty("id").GetInt64(), t.GetProperty("name").GetString() ?? ""))
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var characters = body.TryGetProperty("characters", out var list) && list.ValueKind == JsonValueKind.Array
                ? Names(body, "characters") : null;
            return new(teams, false, characters);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or TaskCanceledException or NotSupportedException)
        {
            return new(null, false);
        }
    }
}

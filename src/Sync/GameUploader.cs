using System.Text;
using System.Text.Json.Nodes;

namespace Sync;

/// <summary>What the last check of one game account's saved file did, for the Uploads page.</summary>
public sealed record UploadStatus(string Text, DateTime AtUtc);

/// <summary>
/// What a send did: Failure null when it went through (or there was nothing to send); otherwise "unlinked",
/// "too_large" or "rejected" (not retried until the file changes), or anything else (retried after a wait).
/// Added: Raid Hub got something new, even if the rest failed. Problem: it went through, but part was turned down.
/// With neither, the Activity page leaves it out.
/// </summary>
internal readonly record struct Sent(string? Failure, string Text, bool Added = false, bool Problem = false);

/// <summary>
/// One saved file Sync sends: what the pages call it, its name, the size it refuses to read past, where each account's last sent version is
/// kept, and how its contents go to Raid Hub. The addon's saved data and RCLootCouncil's loot history are the two.
/// </summary>
internal sealed record SavedKind(
    string Label, string FileName, long MaxBytes, Func<Settings, Dictionary<string, long>> Uploaded,
    Func<SyncApi, string, Settings, Dictionary<string, JsonNode?>, DateTime, Task<Sent>> Send);

/// <summary>
/// Sends the addon's saved file to Raid Hub for each ticked game account. The game writes the file at logout or
/// /reload; once it stops changing, Sync reads it and uploads it. If Raid Hub can't be reached the file simply stays,
/// and Sync tries again a little later, so nothing is lost. Called every few seconds; each call is cheap when
/// nothing has changed.
/// </summary>
internal sealed class GameUploader(
    SyncApi api, Settings settings, Func<string?> key, Func<string?> gameFolder,
    Action unlinked, Action save, Action changed, Func<DateTime>? utcNow = null, SavedKind? kind = null)
{
    private readonly SavedKind kind = kind ?? SavedFiles.Kind;

    // A file whose upload failed, with when to try it again. Only holds for that same version of the file: once the
    // game saves it again, it is tried at once.
    private sealed record Failure(DateTime ModifiedUtc, int Count, DateTime RetryAfterUtc);

    private readonly Func<DateTime> now = utcNow ?? (() => DateTime.UtcNow);
    private readonly Dictionary<string, UploadStatus> status = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Failure> failures = new(StringComparer.OrdinalIgnoreCase);
    private bool running;
    // Moves on each SendAgain(), so a send already out when it was asked doesn't mark the file sent.
    private int resends;

    public IReadOnlyDictionary<string, UploadStatus> Status => status;

    /// <summary>Forgets what was said and any waiting retry, after an unlink.</summary>
    public void Reset()
    {
        status.Clear();
        failures.Clear();
    }

    /// <summary>
    /// Sends every account's file again on the next check, unchanged or not, and drops any wait or stop. For a change on
    /// Sync's side that the file's modified time can't show, such as a newly ticked team.
    /// </summary>
    public void SendAgain()
    {
        resends++;
        kind.Uploaded(settings).Clear();
        failures.Clear();
    }

    public async Task CheckAsync()
    {
        var k = key();
        var root = gameFolder();
        if (running || k is null || root is null) return;
        running = true;
        try
        {
            foreach (var account in settings.Accounts.ToList())
            {
                // The name came from a folder listing; a path in it would lead somewhere else.
                if (account is "" or "." or ".." || Path.GetFileName(account) != account) continue;
                await CheckAccountAsync(k, root, account);
                if (key() != k) return; // Unlinked, or linked again, while this was out.
            }
        }
        finally
        {
            running = false;
        }
    }

    private async Task CheckAccountAsync(string k, string root, string account)
    {
        var path = Path.Combine(root, "WTF", "Account", account, "SavedVariables", kind.FileName);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            Say(account, "No saved data yet. Log in with the addon on, then log out.");
            return;
        }
        var modified = file.LastWriteTimeUtc;
        failures.TryGetValue(account, out var failed);
        var state = SavedFiles.Check(modified, kind.Uploaded(settings).GetValueOrDefault(account), now(),
            failed is not null && failed.ModifiedUtc == modified ? failed.RetryAfterUtc : null);
        switch (state)
        {
            case SavedFileState.StillChanging:
                Say(account, "The game is still saving. Sending in a moment.");
                return;
            case SavedFileState.NothingNew or SavedFileState.WaitingToRetry:
                return; // The last thing said still stands.
        }
        await UploadAsync(k, account, file, modified);
    }

    private async Task UploadAsync(string k, string account, FileInfo file, DateTime modified)
    {
        Dictionary<string, JsonNode?> variables;
        try
        {
            if (file.Length > kind.MaxBytes)
            {
                Stop(account, modified, $"The saved file is over {kind.MaxBytes / (1024 * 1024)} MB. Not sending it.");
                return;
            }
            // The game may still have the file open: read it alongside.
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            variables = LuaTable.Parse(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Retry(account, modified, "Couldn't read the saved file.");
            return;
        }
        catch (LuaParseException e)
        {
            Retry(account, modified, $"Couldn't read the saved file ({e.Message}).");
            return;
        }

        var asked = resends;
        var sent = await kind.Send(api, k, settings, variables, now());
        if (key() != k) return;
        // Sent with what was picked before a resend was asked (a team ticked meanwhile): the next check sends it again.
        if (resends != asked)
        {
            if (sent.Added) { Record(account, sent.Text, added: true); save(); }
            return;
        }
        switch (sent.Failure)
        {
            case null: Done(account, modified, sent); break;
            case "unlinked": unlinked(); break;
            case "too_large" or "rejected": Stop(account, modified, sent.Text, sent.Added); break;
            default: Retry(account, modified, sent.Text, sent.Added); break;
        }
    }

    /// <summary>The addon's saved data (WGA-Raid-Hub #1998), as <see cref="SavedFiles.Kind"/> sends it.</summary>
    internal static async Task<Sent> SendGameData(SyncApi api, string k, Dictionary<string, JsonNode?> variables)
    {
        if (SavedFiles.Payload(variables) is not { } payload) return new(null, "No characters recorded yet.");
        var result = await api.UploadAsync(k, payload, CancellationToken.None);
        return result.Failure switch
        {
            null => new(null, Summary(result), Added: result.Written is { Count: > 0 }, Problem: result.Refused is { Count: > 0 }),
            "too_large" => new("too_large", "The saved file is too big to send (over about 1 MB). Will try again after the next save."),
            "rejected" => new("rejected", "Raid Hub rejected the saved file. Will try again after the next save."),
            var f => new(f, "Couldn't reach Raid Hub."),
        };
    }

    internal static string Summary(UploadResult result)
    {
        var written = result.Written?.Count ?? 0;
        var refused = result.Refused ?? [];
        var text = written > 0 ? $"Uploaded {written} character{(written == 1 ? "" : "s")}."
            : refused.Count == 0 ? "Raid Hub already has it all."
            : "Nothing new.";
        if (refused.Count == 0) return text;
        var names = string.Join(", ", refused.Take(3)) + (refused.Count > 3 ? $" and {refused.Count - 3} more" : "");
        return $"{text} Skipped {names}: not yours, and not on a team you're on the loot council for.";
    }

    private void Done(string account, DateTime modified, Sent sent)
    {
        kind.Uploaded(settings)[account] = modified.Ticks;
        settings.LastUploadUtc = now();
        var recovered = failures.Remove(account);
        Say(account, sent.Text);
        // Listed after a failure even with nothing new, so the failure isn't the last word.
        if (sent.Added || sent.Problem || recovered) Record(account, sent.Text, sent.Added);
        save();
    }

    /// <summary>A try that failed for a reason that may pass: tried again after a wait that grows.</summary>
    private void Retry(string account, DateTime modified, string text, bool added = false)
    {
        var count = failures.TryGetValue(account, out var f) && f.ModifiedUtc == modified ? f.Count + 1 : 1;
        var wait = SavedFiles.Backoff(count);
        failures[account] = new Failure(modified, count, now() + wait);
        // Listed once, not at every try, unless this one got part of it through.
        if (count == 1 || added) { Record(account, text, added); save(); }
        Say(account, $"{text} Trying again in {(wait.TotalMinutes <= 1 ? "a minute" : $"{wait.TotalMinutes:0} minutes")}.");
    }

    /// <summary>A try that will fail the same way again: nothing more until the game saves the file again.</summary>
    private void Stop(string account, DateTime modified, string text, bool added = false)
    {
        failures[account] = new Failure(modified, int.MaxValue, DateTime.MaxValue);
        Say(account, text);
        Record(account, text, added);
        save();
    }

    /// <summary>
    /// Lists it on the Activity page. When nothing was added and it says the same as this account's last line, it takes
    /// that line's place, so the same trouble at every game save stays one line with the latest time.
    /// </summary>
    private void Record(string account, string text, bool added)
    {
        var heading = $"{kind.Label} from {account}:";
        // One line per team goes under the heading, like on the Uploads page.
        var line = $"{heading}{(text.Contains(Environment.NewLine) ? Environment.NewLine : " ")}{text}";
        var last = settings.Activity.FirstOrDefault(e => e.Text.StartsWith(heading, StringComparison.Ordinal));
        if (!added && last?.Text == line) settings.Activity.Remove(last);
        settings.AddActivity(line, now());
    }

    private void Say(string account, string text)
    {
        if (status.TryGetValue(account, out var last) && last.Text == text) return;
        status[account] = new UploadStatus(text, now());
        changed();
    }
}

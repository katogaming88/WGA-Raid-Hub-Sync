using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sync.Tests;

public sealed class GameUploaderTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("sync-tests-").FullName;
    private readonly Settings settings = new() { Accounts = ["ACCOUNT1"] };
    private readonly List<string> sent = [];
    private Func<HttpResponseMessage> answer = () => Ok(1);
    private DateTime now = new(2026, 12, 2, 18, 0, 0, DateTimeKind.Utc);
    private string? key = "device-key";
    private int unlinkedCalls, saves;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string SavedFile(string account = "ACCOUNT1") =>
        Path.Combine(root, "WTF", "Account", account, "SavedVariables", SavedFiles.FileName);

    private static HttpResponseMessage Ok(int written, string[]? refused = null) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new { written = Enumerable.Range(0, written).Select(i => $"Char{i}-Realm"), refused = refused ?? [] }) };

    private GameUploader Uploader()
    {
        var stub = new Stub((_, body) => { sent.Add(body); return answer(); });
        return new GameUploader(new SyncApi(new HttpClient(stub), "https://x/sync"), settings, () => key, () => root,
            unlinked: () => unlinkedCalls++, save: () => saves++, changed: () => { }, () => now);
    }

    private sealed class Stub(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
    }

    /// <summary>A saved file the game finished writing 'quietFor' ago.</summary>
    private DateTime Write(string lua, TimeSpan? quietFor = null, string account = "ACCOUNT1")
    {
        var path = SavedFile(account);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, lua);
        var modified = now - (quietFor ?? TimeSpan.FromSeconds(30));
        File.SetLastWriteTimeUtc(path, modified);
        return modified;
    }

    private const string TwoCharacters = """
        RCPL_DB = {
        ["characters"] = { ["Kato-Stormrage"] = { ["sparks"] = { ["seenAt"] = 5, ["data"] = 3 } } },
        ["guildData"] = { ["Alt-Stormrage"] = { ["receivedAt"] = 6, ["data"] = { ["sparks"] = { ["seenAt"] = 4, ["data"] = 1 } } } },
        ["players"] = { ["Kato-Stormrage"] = {} },
        }
        """;

    [Fact]
    public async Task SendsAFileOnceTheGameHasStoppedWritingItAndDoesNotSendItAgain()
    {
        var modified = Write(TwoCharacters);
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Single(sent);
        var data = JsonDocument.Parse(sent[0]).RootElement;
        Assert.Equal("upload", data.GetProperty("action").GetString());
        var payload = data.GetProperty("data");
        Assert.Equal(3, payload.GetProperty("characters").GetProperty("Kato-Stormrage").GetProperty("sparks").GetProperty("data").GetInt32());
        Assert.Equal(1, payload.GetProperty("guildData").GetProperty("Alt-Stormrage").GetProperty("data").GetProperty("sparks").GetProperty("data").GetInt32());
        Assert.False(payload.TryGetProperty("players", out _)); // only what the upload takes
        Assert.Equal(modified.Ticks, settings.Uploaded["ACCOUNT1"]);
        Assert.Equal(now, settings.LastUploadUtc);
        Assert.Equal("Uploaded 1 character.", uploader.Status["ACCOUNT1"].Text);

        now += TimeSpan.FromMinutes(5);
        await uploader.CheckAsync();
        Assert.Single(sent);
    }

    [Fact]
    public async Task ActivityListsAnUploadAndAFailureOnceButNotACheckWithNothingNew()
    {
        Write(TwoCharacters);
        answer = () => throw new HttpRequestException("no network");
        var uploader = Uploader();
        await uploader.CheckAsync();
        now += TimeSpan.FromMinutes(2);
        await uploader.CheckAsync(); // fails again: not listed again
        Assert.Equal(2, sent.Count);
        Assert.Equal("Addon data from ACCOUNT1: Couldn't reach Raid Hub.", Assert.Single(settings.Activity).Text);
        Assert.Equal(1, saves); // kept even if Sync closes now

        answer = () => Ok(1);
        now += TimeSpan.FromMinutes(5);
        await uploader.CheckAsync();
        Assert.Equal(new ActivityEntry(now, "Addon data from ACCOUNT1: Uploaded 1 character."), settings.Activity[0]);

        answer = () => Ok(0);
        now += TimeSpan.FromMinutes(5);
        Write(TwoCharacters);
        await uploader.CheckAsync();
        Assert.Equal(4, sent.Count);
        Assert.Equal(2, settings.Activity.Count);
    }

    [Fact]
    public async Task TheSameTroubleAtEveryGameSaveStaysOneLineAndEndsWithWhatWorked()
    {
        var uploader = Uploader();
        foreach (var respond in new Func<HttpResponseMessage>[] { () => Ok(0, ["Someone-Realm"]), () => throw new HttpRequestException("no network") })
        {
            answer = respond;
            settings.Activity.Clear();
            for (var i = 0; i < 3; i++)
            {
                now += TimeSpan.FromMinutes(30);
                Write(TwoCharacters);
                await uploader.CheckAsync();
            }
            Assert.Equal(now, Assert.Single(settings.Activity).AtUtc);
        }
        answer = () => Ok(0);
        now += TimeSpan.FromMinutes(30);
        await uploader.CheckAsync();
        Assert.Equal("Addon data from ACCOUNT1: Raid Hub already has it all.", settings.Activity[0].Text);
        Assert.Equal(2, settings.Activity.Count);
    }

    [Fact]
    public void ActivityStaysShortAndSurvivesARestart()
    {
        var path = Path.Combine(root, "settings.json");
        for (var i = 0; i < 60; i++) settings.AddActivity($"Entry {i}", now.AddMinutes(i));
        Assert.True(settings.TrySave(path));
        var kept = Settings.Load(path).Activity;
        Assert.Equal(Settings.ActivityKept, kept.Count);
        Assert.Equal(new ActivityEntry(now.AddMinutes(59), "Entry 59"), kept[0]);
        Assert.Equal(DateTimeKind.Utc, kept[0].AtUtc.Kind);
        File.WriteAllText(path, """{"Activity":[null]}""");
        Assert.Empty(Settings.Load(path).Activity);
    }

    [Fact]
    public void AnUnaskedPriorityCheckIsListedWhenItWroteOrFirstFailed()
    {
        Assert.True(TrayApp.WorthListing(DataWrite.Written, repeated: true, afterFailure: false));
        Assert.False(TrayApp.WorthListing(DataWrite.Unchanged, repeated: false, afterFailure: false));
        Assert.True(TrayApp.WorthListing(DataWrite.Unchanged, repeated: false, afterFailure: true));
        Assert.True(TrayApp.WorthListing(null, repeated: false, afterFailure: false));
        Assert.False(TrayApp.WorthListing(null, repeated: true, afterFailure: true));
        Assert.True(TrayApp.WorthListing(DataWrite.Failed, repeated: false, afterFailure: true));
    }

    [Fact]
    public async Task WaitsWhileTheGameIsStillWritingTheFile()
    {
        Write(TwoCharacters, quietFor: TimeSpan.FromSeconds(3));
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Empty(sent);
        Assert.Contains("still saving", uploader.Status["ACCOUNT1"].Text);
        now += TimeSpan.FromSeconds(8); // 11 seconds since the last change
        await uploader.CheckAsync();
        Assert.Single(sent);
    }

    [Fact]
    public async Task AnUnreachableSiteIsRetriedWithABackoffAndNothingIsLost()
    {
        Write(TwoCharacters);
        answer = () => throw new HttpRequestException("no network");
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Single(sent);
        Assert.Contains("Couldn't reach Raid Hub", uploader.Status["ACCOUNT1"].Text);
        Assert.Contains("again in a minute", uploader.Status["ACCOUNT1"].Text);
        Assert.False(settings.Uploaded.ContainsKey("ACCOUNT1"));

        now += TimeSpan.FromSeconds(30);
        await uploader.CheckAsync();
        Assert.Single(sent); // not yet

        now += TimeSpan.FromSeconds(31);
        await uploader.CheckAsync();
        Assert.Equal(2, sent.Count);
        Assert.Contains("again in 2 minutes", uploader.Status["ACCOUNT1"].Text);

        answer = () => Ok(1);
        now += TimeSpan.FromMinutes(3);
        await uploader.CheckAsync();
        Assert.Equal(3, sent.Count);
        Assert.True(settings.Uploaded.ContainsKey("ACCOUNT1"));
        Assert.Equal("Uploaded 1 character.", uploader.Status["ACCOUNT1"].Text);
    }

    [Fact]
    public async Task AGameThatSavesAgainIsTriedAtOnceWhateverTheWait()
    {
        Write(TwoCharacters);
        answer = () => throw new HttpRequestException("no network");
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Single(sent);

        answer = () => Ok(2);
        now += TimeSpan.FromSeconds(20);
        Write(TwoCharacters.Replace("= 3", "= 4"), quietFor: TimeSpan.FromSeconds(15)); // saved again, still inside the wait
        await uploader.CheckAsync();
        Assert.Equal(2, sent.Count);
        Assert.Equal("Uploaded 2 characters.", uploader.Status["ACCOUNT1"].Text);
    }

    [Fact]
    public async Task AFileThatIsTooBigIsNotRetriedUntilTheGameSavesItAgain()
    {
        Write(TwoCharacters);
        answer = () => new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge);
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Contains("too big", uploader.Status["ACCOUNT1"].Text);
        now += TimeSpan.FromHours(6);
        await uploader.CheckAsync();
        Assert.Single(sent);

        answer = () => Ok(1);
        Write(TwoCharacters.Replace("= 3", "= 4"));
        await uploader.CheckAsync();
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task ARefusedKeyTellsTheAppAndRecordsNothing()
    {
        Write(TwoCharacters);
        answer = () => new HttpResponseMessage(HttpStatusCode.Unauthorized);
        await Uploader().CheckAsync();
        Assert.Equal(1, unlinkedCalls);
        Assert.Empty(settings.Uploaded);
    }

    [Fact]
    public async Task AFileTheAppCannotReadIsRetriedLaterNotSent()
    {
        Write("RCPL_DB = { [\"characters\"] = {");
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Empty(sent);
        Assert.Contains("Couldn't read the saved file", uploader.Status["ACCOUNT1"].Text);
        Assert.Contains("again in a minute", uploader.Status["ACCOUNT1"].Text);
    }

    [Fact]
    public async Task AFileWithNoCharactersYetSendsNothingAndIsNotReadAgain()
    {
        Write("RCPL_DB = { [\"players\"] = {} }");
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Empty(sent);
        Assert.Contains("No characters recorded yet", uploader.Status["ACCOUNT1"].Text);
        Assert.True(settings.Uploaded.ContainsKey("ACCOUNT1"));
    }

    [Fact]
    public async Task SaysSoWhenThereIsNoSavedFileAndOnlyTouchesTickedAccounts()
    {
        Write(TwoCharacters, account: "ACCOUNT2"); // not ticked
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Empty(sent);
        Assert.Contains("No saved data yet", uploader.Status["ACCOUNT1"].Text);
        Assert.False(uploader.Status.ContainsKey("ACCOUNT2"));
    }

    [Theory]
    [InlineData("..", "WTF")] // would read WTF/SavedVariables
    [InlineData("../Elsewhere", "WTF/Elsewhere")]
    [InlineData(".", "WTF/Account")]
    [InlineData("a/b", "WTF/Account/a/b")]
    public async Task AnAccountNameThatIsAPathIsNeverFollowed(string name, string reachedFolder)
    {
        settings.Accounts = [name];
        // A real saved file where following the name would lead, so a pass means it was refused, not just missing.
        var reached = Path.Combine(root, reachedFolder, "SavedVariables", SavedFiles.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(reached)!);
        File.WriteAllText(reached, TwoCharacters);
        File.SetLastWriteTimeUtc(reached, now - TimeSpan.FromMinutes(5));
        await Uploader().CheckAsync();
        Assert.Empty(sent);
    }

    [Fact]
    public async Task DoesNothingWhenNotLinkedOrWithoutAGameFolder()
    {
        Write(TwoCharacters);
        key = null;
        await Uploader().CheckAsync();
        Assert.Empty(sent);
    }

    [Fact]
    public async Task AFileTheGameStillHasOpenCanBeRead()
    {
        Write(TwoCharacters);
        using var open = new FileStream(SavedFile(), FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Write);
        await Uploader().CheckAsync();
        Assert.Single(sent);
    }

    [Fact]
    public void SaysWhatWasWrittenAndWhatWasNotAccepted()
    {
        Assert.Equal("Uploaded 2 characters.", GameUploader.Summary(new(["A", "B"], [], null)));
        Assert.Equal("Raid Hub already has it all.", GameUploader.Summary(new([], [], null)));
        var summary = GameUploader.Summary(new(["A"], ["X-R", "Y-R", "Z-R", "W-R"], null));
        Assert.Contains("Uploaded 1 character.", summary);
        Assert.Contains("X-R, Y-R, Z-R and 1 more", summary);
    }

    // -- The timing rules on their own ---------------------------------------------------------------

    [Fact]
    public void CheckDecidesByModifiedTimeQuietAndWait()
    {
        var t = new DateTime(2026, 12, 2, 18, 0, 0, DateTimeKind.Utc);
        Assert.Equal(SavedFileState.NothingNew, SavedFiles.Check(t, t.Ticks, t.AddHours(1), null));
        Assert.Equal(SavedFileState.NothingNew, SavedFiles.Check(t, t.Ticks + 1, t.AddHours(1), null));
        Assert.Equal(SavedFileState.StillChanging, SavedFiles.Check(t, 0, t.AddSeconds(9), null));
        Assert.Equal(SavedFileState.Ready, SavedFiles.Check(t, 0, t.AddSeconds(10), null));
        Assert.Equal(SavedFileState.WaitingToRetry, SavedFiles.Check(t, 0, t.AddMinutes(1), t.AddMinutes(2)));
        Assert.Equal(SavedFileState.Ready, SavedFiles.Check(t, 0, t.AddMinutes(2), t.AddMinutes(2)));
    }

    [Fact]
    public void TheWaitGrowsToFifteenMinutes()
    {
        Assert.Equal([1d, 1d, 2d, 5d, 15d, 15d], new[] { 0, 1, 2, 3, 4, 50 }.Select(n => SavedFiles.Backoff(n).TotalMinutes));
    }

    [Fact]
    public void ThePayloadIsOnlyWhatTheUploadTakesAndNullWhenThereIsNothing()
    {
        Assert.Null(SavedFiles.Payload(LuaTable.Parse("RCPL_DB = { [\"players\"] = {} }")));
        Assert.Null(SavedFiles.Payload(LuaTable.Parse("Other = 1")));
        Assert.Null(SavedFiles.Payload(LuaTable.Parse("RCPL_DB = { [\"characters\"] = {}, [\"guildData\"] = {} }")));
        var onlyShared = SavedFiles.Payload(LuaTable.Parse("RCPL_DB = { [\"guildData\"] = { [\"A-R\"] = { [\"data\"] = {} } } }"))!;
        Assert.Equal(["characters", "guildData"], onlyShared.Select(p => p.Key));
        Assert.Empty(onlyShared["characters"]!.AsObject());
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Sync.Tests;

public sealed class LootHistoryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("sync-tests-").FullName;
    private readonly Settings settings = new() { Accounts = ["ACCOUNT1"], Teams = [1, 2] };
    private readonly List<JsonElement> sent = [];
    private Func<long, HttpResponseMessage> answer = team => Inserted(team == 1 ? 1 : 2);
    // Midday, so the local day is the same day in any time zone the tests run in.
    private DateTime now = new(2026, 12, 2, 17, 0, 0, DateTimeKind.Utc);
    private int unlinkedCalls;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static HttpResponseMessage Inserted(int n) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new { inserted = n, skipped_duplicate = 0, skipped_not_on_roster = 3 }) };

    private sealed class Stub(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(await request.Content!.ReadAsStringAsync(ct));
    }

    private GameUploader Uploader()
    {
        var stub = new Stub(body =>
        {
            var json = JsonDocument.Parse(body).RootElement.Clone();
            sent.Add(json);
            return answer(json.GetProperty("teamId").GetInt64());
        });
        return new GameUploader(new SyncApi(new HttpClient(stub), "https://x/sync"), settings, () => "device-key", () => root,
            unlinked: () => unlinkedCalls++, save: () => { }, changed: () => { }, () => now, LootHistory.Kind(id => id switch { 1 => "Phoenix", 2 => "Hellfire Rollers", _ => null }));
    }

    private void Write(string lua)
    {
        var path = Path.Combine(root, "WTF", "Account", "ACCOUNT1", "SavedVariables", LootHistory.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, lua);
        File.SetLastWriteTimeUtc(path, now - TimeSpan.FromSeconds(30));
    }

    // The shape RCLootCouncil saves, cut down from a real file: one recent award, one from long ago, and a list with a
    // gap in it (which reads as an object, not a list).
    private const string History = """
        RCLootCouncilDB = { ["global"] = {} }
        RCLootCouncilLootDB = {
        ["factionrealm"] = {
        ["Alliance - Stormrage"] = {
        ["Katorrí-Stormrage"] = {
        {
        ["date"] = "2026/11/25",
        ["time"] = "20:15:00",
        ["id"] = "1792638897-12",
        ["boss"] = "Ula'tek",
        ["instance"] = "The Venomous Abyss-Heroic",
        ["response"] = "Bonus Loot",
        ["lootWon"] = "|cnIQ4:|Hitem:268265::::::::90:250::95:5:6652:13668:13334:12849:13987::::::|h[Aqirbane Reliquary]|h|r",
        },
        {
        ["date"] = "2026/03/17",
        ["id"] = "1700000000-1",
        ["lootWon"] = "|cnIQ4:|Hitem:1::::::::|h[Old]|h|r",
        },
        },
        ["Gappy-Stormrage"] = {
        [1] = { ["date"] = "2026/12/01", ["id"] = "1792700000-3", ["lootWon"] = "|Hitem:5::|h[Five]|h" },
        [3] = { ["date"] = "2026/12/01", ["id"] = "1792700000-4" },
        },
        },
        },
        }
        """;

    [Fact]
    public void TurnsRecentAwardsIntoTheRowsRCLootCouncilsExportGives()
    {
        var rows = LootHistory.Rows(LuaTable.Parse(History), new DateTime(2026, 11, 18));
        Assert.Equal(3, rows.Count);
        var row = rows[0]!.AsObject();
        Assert.Equal("Katorrí-Stormrage", (string?)row["player"]);
        Assert.Equal("1792638897-12", (string?)row["id"]);
        Assert.Equal("2026/11/25", (string?)row["date"]);
        Assert.Equal("20:15:00", (string?)row["time"]);
        Assert.Equal("Aqirbane Reliquary", (string?)row["itemName"]);
        Assert.Equal("268265", (string?)row["itemID"]);
        Assert.Equal("item:268265::::::::90:250::95:5:6652:13668:13334:12849:13987::::::", (string?)row["itemString"]);
        Assert.Equal("Ula'tek", (string?)row["boss"]);
        Assert.Equal("The Venomous Abyss-Heroic", (string?)row["instance"]);
        Assert.Equal("Bonus Loot", (string?)row["response"]);
        // The entry with no link still goes; the import skips what it can't place.
        Assert.Null(rows[2]!["itemID"]);
        Assert.Empty(LootHistory.Rows(LuaTable.Parse("RCLootCouncilDB = {}"), DateTime.MinValue));
    }

    [Fact]
    public async Task SendsTheLastTwoWeeksToEveryTickedTeamAndNotAgainUntilTheFileChanges()
    {
        Write(History);
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Equal([1L, 2L], sent.Select(s => s.GetProperty("teamId").GetInt64()));
        Assert.All(sent, s => Assert.Equal("loot", s.GetProperty("action").GetString()));
        Assert.Equal(["1792638897-12", "1792700000-3", "1792700000-4"],
            sent[0].GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("id").GetString()));
        Assert.Equal(["Phoenix: added 1 loot entry.", "Hellfire Rollers: added 2 loot entries."],
            uploader.Status["ACCOUNT1"].Text.Split(Environment.NewLine));
        Assert.True(settings.LootUploaded.ContainsKey("ACCOUNT1"));
        Assert.False(settings.Uploaded.ContainsKey("ACCOUNT1")); // the addon data's own mark is left alone
        Assert.StartsWith("Loot history from ACCOUNT1:" + Environment.NewLine + "Phoenix: added 1", Assert.Single(settings.Activity).Text);

        now += TimeSpan.FromMinutes(5);
        await uploader.CheckAsync();
        Assert.Equal(2, sent.Count);

        answer = _ => Inserted(0);
        Write(History);
        await uploader.CheckAsync();
        Assert.Equal(4, sent.Count);
        Assert.Single(settings.Activity); // no team had anything new, so nothing to list
    }

    [Fact]
    public async Task LootThatWentInIsListedEvenWhenALaterTeamCouldNotBeReached()
    {
        Write(History);
        answer = team => team == 1 ? Inserted(4) : throw new HttpRequestException("no network");
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Equal(string.Join(Environment.NewLine, "Loot history from ACCOUNT1:", "Phoenix: added 4 loot entries.", "Couldn't reach Raid Hub."),
            Assert.Single(settings.Activity).Text);
        Assert.False(settings.LootUploaded.ContainsKey("ACCOUNT1")); // the rest is still tried again
    }

    [Fact]
    public async Task ATeamThatTurnsItDownIsNamedAndTheRestStillGo()
    {
        Write(History);
        answer = team => team == 2 ? new(HttpStatusCode.Forbidden) : Inserted(0);
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Equal(2, sent.Count);
        Assert.Equal(["Phoenix: nothing new.", "Hellfire Rollers: not sent. Only the team leader can import loot there."],
            uploader.Status["ACCOUNT1"].Text.Split(Environment.NewLine));
        Assert.True(settings.LootUploaded.ContainsKey("ACCOUNT1"));
    }

    [Fact]
    public async Task AnUnreachableSiteIsTriedAgainAndAnUnlinkedKeyUnlinks()
    {
        Write(History);
        answer = _ => throw new HttpRequestException("no network");
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Contains("Couldn't reach Raid Hub", uploader.Status["ACCOUNT1"].Text);
        Assert.False(settings.LootUploaded.ContainsKey("ACCOUNT1"));

        answer = _ => new(HttpStatusCode.Unauthorized);
        now += TimeSpan.FromMinutes(2);
        await uploader.CheckAsync();
        Assert.Equal(1, unlinkedCalls);
    }

    [Fact]
    public async Task NothingIsSentWithNoRecentLootOrNoTeam()
    {
        now = new DateTime(2027, 3, 1, 17, 0, 0, DateTimeKind.Utc);
        Write(History);
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Empty(sent);
        Assert.Equal("No loot in the last 14 days.", uploader.Status["ACCOUNT1"].Text);

        now = new DateTime(2026, 12, 2, 17, 0, 0, DateTimeKind.Utc);
        settings.Teams.Clear();
        settings.LootUploaded.Clear();
        Write(History);
        uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Empty(sent);
        Assert.Contains("Tick a team", uploader.Status["ACCOUNT1"].Text);
    }

    [Fact]
    public async Task ATeamTickedLaterGetsTheSameFileWithoutAnotherSave()
    {
        settings.Teams.Clear();
        Write(History);
        var uploader = Uploader();
        await uploader.CheckAsync();
        Assert.Empty(sent);
        Assert.Contains("Tick a team", uploader.Status["ACCOUNT1"].Text);

        settings.Teams.Add(1);
        uploader.SendAgain();
        await uploader.CheckAsync();
        Assert.Equal([1L], sent.Select(s => s.GetProperty("teamId").GetInt64()));

        settings.Teams.Add(2);
        uploader.SendAgain();
        await uploader.CheckAsync();
        Assert.Equal([1L, 1L, 2L], sent.Select(s => s.GetProperty("teamId").GetInt64()));
    }

    [Fact]
    public async Task ATeamTickedWhileASendIsOutStillGetsTheFile()
    {
        settings.Teams.Remove(2);
        Write(History);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        answer = team =>
        {
            if (sent.Count == 1) { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); }
            return Inserted(1);
        };
        var uploader = Uploader();
        var first = Task.Run(uploader.CheckAsync);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        settings.Teams.Add(2);
        uploader.SendAgain();
        release.Set();
        await first;
        Assert.False(settings.LootUploaded.ContainsKey("ACCOUNT1"));

        await uploader.CheckAsync();
        Assert.Equal([1L, 1L, 2L], sent.Select(s => s.GetProperty("teamId").GetInt64()));
        Assert.True(settings.LootUploaded.ContainsKey("ACCOUNT1"));
    }
}

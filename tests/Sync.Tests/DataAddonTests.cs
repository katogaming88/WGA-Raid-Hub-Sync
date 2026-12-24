using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Sync.Tests;

public sealed class DataAddonTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("sync-tests-").FullName;
    private string AddOns => Path.Combine(root, "Interface", "AddOns");
    private string Dir => Path.Combine(AddOns, DataAddon.Folder);
    private string Lua => Path.Combine(Dir, "Data.lua");
    private string Toc => Path.Combine(Dir, "WGA_RaidHub_Data.toc");

    public DataAddonTests() => Directory.CreateDirectory(AddOns);

    public void Dispose() => Directory.Delete(root, recursive: true);

    // A team's export as the site sends it: each track in the shape /rcpl import takes.
    private static JsonElement Export(string writtenAt = "2026-12-02T20:15:00.123+00:00", int format = 1, string heroItems = "[\"Kato-Stormrage\"]")
    {
        var json = """
        {"formatVersion":@@FORMAT@@,"writtenAt":"@@WRITTEN@@","teamId":1,"season":"MID2","tracks":{
          "Hero":{"players":{"Kato-Stormrage":{"helm":{"bis":[123]}},"R\u00ed-Stormrage":{"neck":{"bis":[456]}}},
                  "priority":{"123":{"H":@@HERO@@,"H_status":["bis"]},"789":{"H":["R\u00ed-Stormrage"]}},
                  "statusLabels":{"bis":"BiS"},"team":{"id":1,"name":"Phoenix"}},
          "Myth":{"players":{"Kato-Stormrage":{"helm":{"bis":[123]}}},
                  "priority":{"123":{"M":["Kato-Stormrage"],"M_status":["bis"]}},
                  "statusLabels":{"bis":"BiS"}}}}
        """.Replace("@@FORMAT@@", format.ToString()).Replace("@@WRITTEN@@", writtenAt).Replace("@@HERO@@", heroItems);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    // -- Merge and Lua -----------------------------------------------------------------------------

    [Fact]
    public void MergeJoinsTheTwoTracksIntoOneDataset()
    {
        var data = DataAddon.Merge(Export());
        Assert.Equal(["Kato-Stormrage", "R\u00ed-Stormrage"], data["players"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        var item = data["priority"]!["123"]!.AsObject();
        Assert.Equal(["H", "H_status", "M", "M_status"], item.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("BiS", (string)data["statusLabels"]!["bis"]!);
        Assert.NotNull(data["priority"]!["789"]!["H"]);
        Assert.Equal("Phoenix", (string)data["team"]!["name"]!);
        Assert.Equal(1, (int)data["team"]!["id"]!);
    }

    [Fact]
    public void MergeKeepsSimGainsApartByDifficulty()
    {
        var export = JsonDocument.Parse("""
        {"tracks":{"Hero":{"sims":{"gains":{"123":{"Kato-Stormrage":1.5}},"outOfDate":[]}},"Myth":{}}}
        """).RootElement;
        var sims = DataAddon.Merge(export)["sims"]!.AsObject();
        Assert.Equal(["H"], sims.Select(p => p.Key));
        Assert.Equal(1.5, (double)sims["H"]!["gains"]!["123"]!["Kato-Stormrage"]!);
        Assert.False(DataAddon.Merge(Export()).ContainsKey("sims"));
    }

    [Fact]
    public void LuaIsAsciiAndKeepsNamesIntact()
    {
        var lua = DataAddon.ToLua(DataAddon.Merge(Export()));
        Assert.All(lua, c => Assert.True(c < 128));
        // "Ri" with an acute accent is two UTF-8 bytes: the game reads the escapes back as that one letter.
        Assert.Contains("R\\195\\173-Stormrage", lua);
        Assert.Contains("[\"123\"]={", lua);
    }

    [Fact]
    public void LuaEscapesQuotesBackslashesAndControlCharacters()
    {
        var lua = DataAddon.ToLua(JsonNode("{\"a\":\"say \\\"hi\\\" \\\\ now\\nok\",\"n\":1.5,\"t\":true,\"z\":[1,null,2]}"));
        Assert.Equal("{[\"a\"]=\"say \\\"hi\\\" \\\\ now\\010ok\",[\"n\"]=1.5,[\"t\"]=true,[\"z\"]={1,false,2,},}", lua);
    }

    [Fact]
    public void TheSameDataAlwaysMakesTheSameLua()
    {
        var a = DataAddon.ToLua(JsonNode("{\"b\":1,\"a\":{\"y\":1,\"x\":2}}"));
        var b = DataAddon.ToLua(JsonNode("{\"a\":{\"x\":2,\"y\":1},\"b\":1}"));
        Assert.Equal(a, b);
    }

    private static System.Text.Json.Nodes.JsonNode JsonNode(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!;

    // -- Writing -----------------------------------------------------------------------------------

    [Fact]
    public void WritesBothFilesWithTheMarkersAndTheEpochTime()
    {
        var result = DataAddon.Write(AddOns, Export());
        Assert.Equal(new DataWriteResult(DataWrite.Written, 1), result);
        var lua = File.ReadAllText(Lua);
        Assert.Matches(@"^-- WGA Raid Hub Sync data file: revision 1 hash [0-9a-f]{64}\n", lua);
        Assert.Contains("WGA_RaidHub_Data = {", lua);
        Assert.Contains("revision = 1,", lua);
        Assert.Contains($"generatedAt = {DateTimeOffset.Parse("2026-12-02T20:15:00Z").ToUnixTimeSeconds()},", lua);
        Assert.All(lua, c => Assert.True(c < 128));
        var toc = File.ReadAllText(Toc);
        Assert.Contains("## X-WGA-Sync: generated", toc);
        Assert.Contains("Data.lua", toc);
        Assert.All(toc, c => Assert.True(c < 128));
        Assert.Empty(Directory.GetFiles(Dir, "*.tmp"));
    }

    [Fact]
    public void DoesNothingWhenTheDataIsUnchangedEvenThoughTheSiteStampsANewTime()
    {
        DataAddon.Write(AddOns, Export());
        var before = (File.ReadAllText(Lua), File.GetLastWriteTimeUtc(Lua), File.GetLastWriteTimeUtc(Toc));
        Thread.Sleep(30);
        var result = DataAddon.Write(AddOns, Export(writtenAt: "2026-12-03T08:00:00+00:00"));
        Assert.Equal(new DataWriteResult(DataWrite.Unchanged, 1), result);
        Assert.Equal(before, (File.ReadAllText(Lua), File.GetLastWriteTimeUtc(Lua), File.GetLastWriteTimeUtc(Toc)));
    }

    [Fact]
    public void UnchangedDataIsRefreshedOnceTheFileIsHalfADayOldSoTheGamesAgeStaysHonest()
    {
        DataAddon.Write(AddOns, Export(writtenAt: "2026-12-02T20:00:00+00:00"));
        // Just under 12 hours later: nothing to do.
        Assert.Equal(DataWrite.Unchanged, DataAddon.Write(AddOns, Export(writtenAt: "2026-12-03T07:59:00+00:00")).Outcome);
        // 12 hours later, same data: rewritten with the new time and the next revision.
        var result = DataAddon.Write(AddOns, Export(writtenAt: "2026-12-03T08:00:00+00:00"));
        Assert.Equal(new DataWriteResult(DataWrite.Written, 2), result);
        var lua = File.ReadAllText(Lua);
        Assert.Contains($"generatedAt = {DateTimeOffset.Parse("2026-12-03T08:00:00Z").ToUnixTimeSeconds()},", lua);
        // The refresh restarts the clock.
        Assert.Equal(DataWrite.Unchanged, DataAddon.Write(AddOns, Export(writtenAt: "2026-12-03T09:00:00+00:00")).Outcome);
    }

    [Fact]
    public void ASiteClockThatRunsBackwardsDoesNotRefresh()
    {
        DataAddon.Write(AddOns, Export(writtenAt: "2026-12-02T20:00:00+00:00"));
        Assert.Equal(DataWrite.Unchanged, DataAddon.Write(AddOns, Export(writtenAt: "2026-12-01T20:00:00+00:00")).Outcome);
    }

    [Fact]
    public void ChangedDataIsWrittenAgainWithTheNextRevision()
    {
        DataAddon.Write(AddOns, Export());
        var result = DataAddon.Write(AddOns, Export(heroItems: "[\"Kato-Stormrage\",\"Alt-Stormrage\"]"));
        Assert.Equal(new DataWriteResult(DataWrite.Written, 2), result);
        Assert.Contains("revision = 2,", File.ReadAllText(Lua));
        Assert.Contains("Alt-Stormrage", File.ReadAllText(Lua));
    }

    [Fact]
    public void AFileSyncDidNotWriteIsNeverTouchedAndNothingElseIsWritten()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Lua, "-- somebody else's file\nWGA_RaidHub_Data = { mine = true }\n");
        var result = DataAddon.Write(AddOns, Export());
        Assert.Equal(DataWrite.Foreign, result.Outcome);
        Assert.Equal(Lua, result.Detail);
        Assert.Equal("-- somebody else's file\nWGA_RaidHub_Data = { mine = true }\n", File.ReadAllText(Lua));
        Assert.False(File.Exists(Toc));
    }

    [Fact]
    public void AForeignTocIsNeverTouchedAndTheLuaIsNotWrittenEither()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Toc, "## Title: Not ours\nOther.lua\n");
        var result = DataAddon.Write(AddOns, Export());
        Assert.Equal(new DataWriteResult(DataWrite.Foreign, 0, Toc), result);
        Assert.Equal("## Title: Not ours\nOther.lua\n", File.ReadAllText(Toc));
        Assert.False(File.Exists(Lua));
    }

    [Fact]
    public void OtherFilesInTheFolderAreLeftAlone()
    {
        DataAddon.Write(AddOns, Export());
        File.WriteAllText(Path.Combine(Dir, "notes.txt"), "mine");
        DataAddon.Write(AddOns, Export(heroItems: "[\"Other-Stormrage\"]"));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Dir, "notes.txt")));
    }

    [Fact]
    public void AnEditedFileOfOursIsReplacedNotTrusted()
    {
        DataAddon.Write(AddOns, Export());
        File.WriteAllText(Lua, File.ReadAllText(Lua).Replace("Kato-Stormrage", "Edited-Stormrage"));
        var result = DataAddon.Write(AddOns, Export());
        Assert.Equal(new DataWriteResult(DataWrite.Written, 2), result);
        Assert.DoesNotContain("Edited-Stormrage", File.ReadAllText(Lua));
    }

    [Fact]
    public void AFolderThatIsALinkIsRefused()
    {
        var elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        using (var mk = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{Dir}\" \"{elsewhere}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            mk.WaitForExit();
            Assert.Equal(0, mk.ExitCode);
        }
        try
        {
            var result = DataAddon.Write(AddOns, Export());
            Assert.Equal(DataWrite.Foreign, result.Outcome);
            Assert.Empty(Directory.GetFiles(elsewhere));
        }
        finally
        {
            Directory.Delete(Dir); // The junction only: a recursive delete of the temp folder must not follow it.
        }
    }

    [Fact]
    public void ANewerOrBrokenExportIsRefusedAndNothingIsWritten()
    {
        Assert.Equal(DataWrite.UnknownFormat, DataAddon.Write(AddOns, Export(format: 2)).Outcome);
        Assert.Equal(DataWrite.UnknownFormat, DataAddon.Write(AddOns, JsonDocument.Parse("{\"formatVersion\":1}").RootElement).Outcome);
        Assert.Equal(DataWrite.UnknownFormat, DataAddon.Write(AddOns, Export(writtenAt: "not a time")).Outcome);
        Assert.False(Directory.Exists(Dir));
    }

    [Fact]
    public void AMissingAddOnsFolderIsAFailureNotAnInventedOne()
    {
        var result = DataAddon.Write(Path.Combine(root, "nowhere", "AddOns"), Export());
        Assert.Equal(DataWrite.Failed, result.Outcome);
        Assert.False(Directory.Exists(Path.Combine(root, "nowhere")));
    }

    [Fact]
    public void TheTocFollowsTheMainAddonsSupportedGameVersions()
    {
        DataAddon.Write(AddOns, Export());
        Assert.Contains("## Interface: 120100, 120105, 120107\n", File.ReadAllText(Toc)); // no main addon found: the fallback

        var main = Path.Combine(AddOns, "RCLootCouncil_PriorityLoot");
        Directory.CreateDirectory(main);
        File.WriteAllText(Path.Combine(main, "RCLootCouncil_PriorityLoot.toc"), "## Interface: 120100, 120105, 120107, 120200\n## Title: x\n");
        var result = DataAddon.Write(AddOns, Export());
        Assert.Equal(new DataWriteResult(DataWrite.Written, 2), result); // only the toc differs, and it is rewritten
        Assert.Contains("## Interface: 120100, 120105, 120107, 120200\n", File.ReadAllText(Toc));
    }

    // -- The export call ---------------------------------------------------------------------------

    private sealed class Stub(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public string Body = "";
        public HttpRequestMessage? Seen;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return answer(request, Body);
        }
    }

    [Fact]
    public async Task ExportSendsTheKeyAndTeamAndReturnsTheExport()
    {
        var stub = new Stub((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { formatVersion = 1 }) });
        var result = await new SyncApi(new HttpClient(stub), "https://x/sync").ExportAsync("device-key", 7, default);
        Assert.Null(result.Failure);
        Assert.Equal(1, result.Export!.Value.GetProperty("formatVersion").GetInt32());
        Assert.Equal("device-key", stub.Seen!.Headers.GetValues("X-Sync-Key").Single());
        var sent = JsonDocument.Parse(stub.Body).RootElement;
        Assert.Equal("export", sent.GetProperty("action").GetString());
        Assert.Equal(7, sent.GetProperty("teamId").GetInt64());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "unlinked")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.InternalServerError, "unreachable")]
    [InlineData(HttpStatusCode.BadGateway, "unreachable")]
    public async Task ExportTellsARefusedKeyAndATeamNotAllowedFromAnOutage(HttpStatusCode status, string failure)
    {
        var stub = new Stub((_, _) => new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"x\"}") });
        var result = await new SyncApi(new HttpClient(stub), "https://x").ExportAsync("k", 1, default);
        Assert.Equal(new ExportResult(null, failure), result);
    }

    [Fact]
    public async Task ExportCallsAnOfflineSiteOrOddAnswerUnreachable()
    {
        var offline = new Stub((_, _) => throw new HttpRequestException("no network"));
        Assert.Equal("unreachable", (await new SyncApi(new HttpClient(offline), "https://x").ExportAsync("k", 1, default)).Failure);
        var odd = new Stub((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[1]", Encoding.UTF8, "application/json") });
        Assert.Equal("unreachable", (await new SyncApi(new HttpClient(odd), "https://x").ExportAsync("k", 1, default)).Failure);
    }

    [Fact]
    public void WhatTheOfficerIsToldReadsInPlainWords()
    {
        Assert.Contains("revision 3", TrayApp.Describe(new(DataWrite.Written, 3), "Phoenix"));
        Assert.Contains("next login or /reload", TrayApp.Describe(new(DataWrite.Written, 3), "Phoenix"));
        Assert.Contains("already up to date", TrayApp.Describe(new(DataWrite.Unchanged, 3), "Phoenix"));
        Assert.Contains(@"C:\x\Data.lua", TrayApp.Describe(new(DataWrite.Foreign, 0, @"C:\x\Data.lua"), "Phoenix"));
        Assert.Contains("Update Sync", TrayApp.Describe(new(DataWrite.UnknownFormat), "Phoenix"));
        Assert.Contains("hasn't changed", TrayApp.Describe(new(DataWrite.Failed, 0, "disk full"), "Phoenix"));
    }
}

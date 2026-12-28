using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Sync.Tests;

public sealed class LinkTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("sync-tests-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void ChallengeIsTheStandardPkceHashOfTheVerifier()
    {
        // The worked example from RFC 7636, which the site's redeem_sync_link_code checks the same way.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            Link.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void NewVerifiersAreUniqueAndHashToTheFormatTheSiteAccepts()
    {
        var a = Link.NewVerifier();
        Assert.NotEqual(a, Link.NewVerifier());
        Assert.Matches("^[A-Za-z0-9_-]{43}$", a);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", Link.Challenge(a));
    }

    [Fact]
    public void PageUrlEscapesAndClipsWhatTheSiteLimits()
    {
        var url = Link.PageUrl("https://site.example/", "KATO PC", "Windows", "chal", 51234);
        Assert.Equal("https://site.example/sync/link?device=KATO%20PC&system=Windows&challenge=chal&port=51234", url);
        Assert.Contains($"device={new string('a', 64)}&", Link.PageUrl("https://s", new string('a', 90), "Windows", "c", 1));
        Assert.Contains($"system={new string('b', 32)}&", Link.PageUrl("https://s", "d", new string('b', 50), "c", 1));
    }

    [Theory]
    [InlineData("GET /callback?code=abc123 HTTP/1.1", "abc123")]
    [InlineData("GET /callback?code=a%2Bb HTTP/1.1", "a+b")]
    public void ReadsTheCodeFromTheCallback(string line, string code) =>
        Assert.Equal(new LinkAnswer(code), Link.ParseRequestLine(line));

    [Fact]
    public void ReadsCancelFromTheCallback() =>
        Assert.Equal(new LinkAnswer(null), Link.ParseRequestLine("GET /callback?error=cancelled HTTP/1.1"));

    [Theory]
    [InlineData("")]
    [InlineData("GET /favicon.ico HTTP/1.1")]
    [InlineData("GET /callback HTTP/1.1")]
    [InlineData("GET /callback?code= HTTP/1.1")]
    [InlineData("GET /callback?error=other HTTP/1.1")]
    [InlineData("POST /callback?code=abc HTTP/1.1")]
    [InlineData("GET /callback/more?code=abc HTTP/1.1")]
    [InlineData("GET http://elsewhere/callback?code=abc HTTP/1.1")]
    public void IgnoresAnythingElse(string line) => Assert.Null(Link.ParseRequestLine(line));

    [Fact]
    public void ReadsTooLongACodeAsNothing() =>
        Assert.Null(Link.ParseRequestLine($"GET /callback?code={new string('x', 201)} HTTP/1.1"));

    private static async Task<string> Get(int port, string path)
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync($"http://127.0.0.1:{port}{path}");
        return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
    }

    [Fact]
    public async Task CatcherSkipsStrayRequestsAndReturnsTheCode()
    {
        using var catcher = new LoopbackCatcher();
        var waiting = catcher.WaitAsync(CancellationToken.None);
        Assert.StartsWith("404", await Get(catcher.Port, "/favicon.ico"));
        Assert.False(waiting.IsCompleted);
        Assert.StartsWith("200", await Get(catcher.Port, "/callback?code=one-time"));
        Assert.Equal(new LinkAnswer("one-time"), await waiting);
    }

    [Fact]
    public async Task CatcherReportsCancel()
    {
        using var catcher = new LoopbackCatcher();
        var waiting = catcher.WaitAsync(CancellationToken.None);
        Assert.Contains("cancelled", await Get(catcher.Port, "/callback?error=cancelled"));
        Assert.Equal(new LinkAnswer(null), await waiting);
    }

    [Fact]
    public async Task CatcherStopsWhenCancelled()
    {
        using var catcher = new LoopbackCatcher();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catcher.WaitAsync(cts.Token));
    }

    // -- SyncApi ---------------------------------------------------------------------------------

    private sealed class Stub(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen;
        public string Body = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen = request;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return answer(request, Body);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = JsonContent.Create(body) };

    [Fact]
    public async Task LinkSwapsTheCodeAndSecretForAKey()
    {
        var stub = new Stub((_, _) => Json(HttpStatusCode.OK, new { key = "device-key" }));
        var result = await new SyncApi(new HttpClient(stub), "https://x/sync").LinkAsync("the-code", "the-secret", default);
        Assert.Equal(new LinkResult("device-key", null), result);
        var sent = JsonDocument.Parse(stub.Body).RootElement;
        Assert.Equal("link", sent.GetProperty("action").GetString());
        Assert.Equal("the-code", sent.GetProperty("code").GetString());
        Assert.Equal("the-secret", sent.GetProperty("verifier").GetString());
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("wrong_secret")]
    public async Task LinkPassesOnTheSitesReason(string error)
    {
        var stub = new Stub((_, _) => Json(HttpStatusCode.BadRequest, new { error }));
        Assert.Equal(new LinkResult(null, error), await new SyncApi(new HttpClient(stub), "https://x").LinkAsync("c", "v", default));
    }

    [Fact]
    public async Task LinkCallsAnUnreachableSiteUnreachable()
    {
        var offline = new Stub((_, _) => throw new HttpRequestException("no network"));
        Assert.Equal("unreachable", (await new SyncApi(new HttpClient(offline), "https://x").LinkAsync("c", "v", default)).Error);
        var html = new Stub((_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") });
        Assert.Equal("unreachable", (await new SyncApi(new HttpClient(html), "https://x").LinkAsync("c", "v", default)).Error);
    }

    [Fact]
    public async Task TeamsAreSentTheKeyAndListedByName()
    {
        var stub = new Stub((_, _) => Json(HttpStatusCode.OK, new
        {
            teams = new[] { new { id = 7, name = "Wrathless" }, new { id = 2, name = "Hellfire Rollers" }, new { id = 3, name = "phoenix" } },
        }));
        var result = await new SyncApi(new HttpClient(stub), "https://x").TeamsAsync("device-key", default);
        Assert.False(result.Refused);
        Assert.Equal(["Hellfire Rollers", "phoenix", "Wrathless"], result.Teams!.Select(t => t.Name));
        Assert.Equal(2, result.Teams![0].Id);
        Assert.Equal("device-key", stub.Seen!.Headers.GetValues("X-Sync-Key").Single());
        Assert.Equal("teams", JsonDocument.Parse(stub.Body).RootElement.GetProperty("action").GetString());
    }

    [Fact]
    public async Task LinkedCharactersComeWithTheTeamsAndAreNullWhenLeftOut()
    {
        var sent = new Stub((_, _) => Json(HttpStatusCode.OK, new { teams = Array.Empty<object>(), characters = new[] { "A-R" } }));
        Assert.Equal(["A-R"], (await new SyncApi(new HttpClient(sent), "https://x").TeamsAsync("k", default)).Characters!);
        var left = new Stub((_, _) => Json(HttpStatusCode.OK, new { teams = Array.Empty<object>() }));
        Assert.Null((await new SyncApi(new HttpClient(left), "https://x").TeamsAsync("k", default)).Characters);
    }

    [Fact]
    public async Task ARefusedKeyIsNotMistakenForAnOutage()
    {
        var refused = new Stub((_, _) => Json(HttpStatusCode.Unauthorized, new { error = "unlinked" }));
        Assert.Equal(new TeamsResult(null, true), await new SyncApi(new HttpClient(refused), "https://x").TeamsAsync("k", default));
        var down = new Stub((_, _) => Json(HttpStatusCode.InternalServerError, new { error = "server" }));
        Assert.Equal(new TeamsResult(null, false), await new SyncApi(new HttpClient(down), "https://x").TeamsAsync("k", default));
        var odd = new Stub((_, _) => Json(HttpStatusCode.OK, new { nope = 1 }));
        Assert.Equal(new TeamsResult(null, false), await new SyncApi(new HttpClient(odd), "https://x").TeamsAsync("k", default));
    }

    [Fact]
    public async Task AnEmptyTeamListIsNotAFailure()
    {
        var stub = new Stub((_, _) => Json(HttpStatusCode.OK, new { teams = Array.Empty<object>() }));
        var result = await new SyncApi(new HttpClient(stub), "https://x").TeamsAsync("k", default);
        Assert.Empty(result.Teams!);
    }

    // -- DeviceKey -------------------------------------------------------------------------------

    [Fact]
    public void TheKeyIsStoredEncryptedAndReadBack()
    {
        var path = Path.Combine(root, "sub", "device.key");
        Assert.Null(DeviceKey.Load(path));
        Assert.True(DeviceKey.TrySave(path, "secret-key-value"));
        Assert.DoesNotContain("secret-key-value", File.ReadAllText(path));
        Assert.Equal("secret-key-value", DeviceKey.Load(path));
        DeviceKey.Delete(path);
        Assert.Null(DeviceKey.Load(path));
        DeviceKey.Delete(path); // Already gone: not an error.
    }

    [Fact]
    public void ADamagedKeyFileReadsAsNoKey()
    {
        var path = Path.Combine(root, "device.key");
        File.WriteAllText(path, "not encrypted at all");
        Assert.Null(DeviceKey.Load(path));
    }

    // -- What the officer is told ------------------------------------------------------------------

    [Fact]
    public void NeedsALookLeadsWithLinkingThenTeams()
    {
        Assert.Contains("Link to Raid Hub", TrayApp.NeedsALook(@"C:\wow", @"C:\wow", 1, linked: false)[0]);
        Assert.Contains("Link it again", TrayApp.NeedsALook(@"C:\wow", @"C:\wow", 1, linked: false, keyRefused: true)[0]);
        Assert.Contains("No teams ticked", TrayApp.NeedsALook(@"C:\wow", @"C:\wow", 1, linked: true, teamsTicked: 0)[0]);
        Assert.Empty(TrayApp.NeedsALook(@"C:\wow", @"C:\wow", 1, linked: true, teamsTicked: 2));
    }

    [Fact]
    public void LinkFailuresReadInPlainWords()
    {
        Assert.Contains("expired", TrayApp.LinkFailure("expired"));
        Assert.Contains("Linking failed", TrayApp.LinkFailure("wrong_secret"));
        Assert.Contains("Couldn't reach", TrayApp.LinkFailure("unreachable"));
        Assert.Contains("Couldn't reach", TrayApp.LinkFailure(null));
    }
}

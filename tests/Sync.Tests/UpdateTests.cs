using System.Net;
using Sync;

namespace Sync.Tests;

public class UpdateTests
{
    private sealed class Answer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    private static Task<(Version? Newer, bool Failed)> Check(HttpStatusCode status, string body) =>
        new Update(new HttpClient(new Answer(status, body)), "").CheckAsync("0.7.1", CancellationToken.None);

    [Theory]
    [InlineData("v0.8.0", "0.8.0")]
    [InlineData("v0.7.10", "0.7.10")]
    [InlineData("v0.7.1", null)]
    [InlineData("v0.7.0", null)]
    [InlineData("nightly", null)]
    public void OnlyANewerVersionIsOffered(string tag, string? expected) =>
        Assert.Equal(expected, Update.Newer(tag, "0.7.1")?.ToString());

    [Fact]
    public async Task ReadsTheLatestRelease() =>
        Assert.Equal((new Version(0, 8, 0), false), await Check(HttpStatusCode.OK,
            """{"tag_name":"v0.8.0","assets":[{"name":"WGA-Raid-Hub-Sync-Setup.exe"}]}"""));

    [Fact]
    public async Task AReleaseWithoutItsSetupFileIsNotOfferedYet() =>
        Assert.Equal((null, false), await Check(HttpStatusCode.OK, """{"tag_name":"v0.8.0","assets":[]}"""));

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "{}")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "{}")]
    public async Task AnAnswerItCantReadIsAFailure(HttpStatusCode status, string body) =>
        Assert.Equal((null, true), await Check(status, body));
}

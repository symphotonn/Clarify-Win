using System.Net;
using System.Net.Http;
using System.Text;
using Clarify.Windows.Services;
using Xunit;

namespace Clarify.Windows.Tests;

public sealed class UpdateCheckerTests
{
    private static readonly Version Running = new(1, 0, 3, 0); // as the assembly reports it

    [Theory]
    [InlineData("v1.1.0", true)]
    [InlineData("1.0.4", true)]
    [InlineData("v2.0", true)]
    [InlineData("v1.0.3", false)]
    [InlineData("v1.0.2", false)]
    [InlineData("v1.0", false)]
    [InlineData("v1.2.0-beta.1", false)]
    [InlineData("v1.2.0+build", false)]
    [InlineData("latest", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsNewer_ComparesReleaseVersions(string? tag, bool expected)
    {
        Assert.Equal(expected, UpdateChecker.IsNewer(tag, Running, out _));
    }

    [Fact]
    public void ParseRelease_ReadsTheTagAndPage()
    {
        var update = UpdateChecker.ParseRelease(
            """{"tag_name":"v1.1.0","html_url":"https://github.com/symphotonn/Clarify-Win/releases/tag/v1.1.0","draft":false,"prerelease":false}""",
            Running);

        Assert.NotNull(update);
        Assert.Equal(new Version(1, 1, 0), update!.Version);
        Assert.Equal("v1.1.0", update.Tag);
        Assert.EndsWith("/releases/tag/v1.1.0", update.Url);
    }

    [Theory]
    [InlineData("""{"tag_name":"v1.1.0","prerelease":true}""")]
    [InlineData("""{"tag_name":"v1.1.0","draft":true}""")]
    [InlineData("""{"message":"API rate limit exceeded"}""")]
    [InlineData("not json")]
    public void ParseRelease_IgnoresWhatIsntAReleaseToOffer(string json)
    {
        Assert.Null(UpdateChecker.ParseRelease(json, Running));
    }

    [Fact]
    public void ParseRelease_OpensOnlyThisRepositorysPages()
    {
        var update = UpdateChecker.ParseRelease("""{"tag_name":"v1.1.0","html_url":"https://example.com/evil"}""", Running);
        Assert.Equal(UpdateChecker.ReleasesPage, update!.Url);
    }

    [Fact]
    public async Task CheckAsync_Offline_MeansNoUpdate()
    {
        var checker = new UpdateChecker(new HttpClient(new FailingHandler()));
        Assert.Null(await checker.CheckAsync(Running));
    }

    [Fact]
    public async Task CheckAsync_SendsAUserAgent_AndReadsTheRelease()
    {
        var handler = new ReleaseHandler("""{"tag_name":"v1.1.0","html_url":"https://github.com/symphotonn/Clarify-Win/releases/tag/v1.1.0"}""");
        var checker = new UpdateChecker(new HttpClient(handler));

        var update = await checker.CheckAsync(Running);

        Assert.Equal("v1.1.0", update?.Tag);
        Assert.False(string.IsNullOrEmpty(handler.UserAgent));
        Assert.Equal(UpdateChecker.LatestReleaseApi, handler.Uri);
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No network");
    }

    private sealed class ReleaseHandler(string body) : HttpMessageHandler
    {
        public string? UserAgent { get; private set; }
        public string? Uri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            UserAgent = request.Headers.UserAgent.ToString();
            Uri = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }
}

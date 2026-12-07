using System.Net;
using System.Text.RegularExpressions;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>Defence in depth for the leaderboard page: even if a hostile name were stored, it must not run.</summary>
public sealed partial class PageTests(ScoreLogApiFactory factory) : IClassFixture<ScoreLogApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Page_IsServedWithStrictContentSecurityPolicy()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetPathAsync("/");
        var csp = string.Join(';', response.Headers.GetValues("Content-Security-Policy"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("default-src 'none'", csp, StringComparison.Ordinal);
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/leaderboard")]
    [InlineData("/app.js")]
    public async Task EveryResponse_ForbidsContentSniffingAndFraming(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetPathAsync(path);

        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
    }

    [Fact]
    public async Task Page_HasNoInlineScript()
    {
        // Inline scripts would need 'unsafe-inline' in the policy; keep every script in a file.
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/", UriKind.Relative), Ct);

        Assert.DoesNotMatch(InlineScript(), html);
        Assert.DoesNotMatch(InlineEventHandler(), html);
    }

    [Fact]
    public async Task Script_RendersDataAsTextOnly()
    {
        using var client = factory.CreateClient();

        var script = await client.GetStringAsync(new Uri("/app.js", UriKind.Relative), Ct);
        var code = LineComment().Replace(script, string.Empty); // the comments may name the sinks they avoid

        Assert.Contains("textContent", code, StringComparison.Ordinal);
        Assert.DoesNotMatch(HtmlSinks(), code);
    }

    [GeneratedRegex(@"<script(?![^>]*\ssrc=)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InlineScript();

    [GeneratedRegex(@"<[^>]+\son[a-z]+\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex InlineEventHandler();

    [GeneratedRegex(@"^\s*//.*$", RegexOptions.Multiline)]
    private static partial Regex LineComment();

    [GeneratedRegex(@"\b(innerHTML|outerHTML|insertAdjacentHTML|document\.write|eval)\b")]
    private static partial Regex HtmlSinks();
}

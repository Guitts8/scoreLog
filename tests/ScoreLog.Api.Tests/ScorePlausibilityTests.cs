using System.Net;
using Microsoft.EntityFrameworkCore;
using ScoreLog.Api.Domain;
using ScoreLog.Api.Scores;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>
/// Defence: a score impossible for the match duration is refused. Uses its own rule values (not the
/// placeholders in appsettings.json) to also prove the rules come from configuration.
/// </summary>
public sealed class ScorePlausibilityTests(ScorePlausibilityTests.RulesFactory factory)
    : IClassFixture<ScorePlausibilityTests.RulesFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(5, 50)]      // minimum duration, at the rate limit
    [InlineData(60, 600)]    // exactly 10 points per second
    [InlineData(600, 5000)]  // maximum duration, at the absolute ceiling
    public async Task Submit_PlausibleScore_IsAccepted(int seconds, long score)
    {
        var (status, match) = await PlayAsync(TimeSpan.FromSeconds(seconds), score);

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(MatchStatus.Accepted, match.Status);
    }

    [Theory]
    [InlineData(60, 601, ScorePlausibility.ScoreRateExceeded)]
    [InlineData(4, 0, ScorePlausibility.MatchTooShort)]
    [InlineData(601, 10, ScorePlausibility.MatchTooLong)]
    [InlineData(599, 5001, ScorePlausibility.ScoreAboveMaximum)]
    public async Task Submit_ImpossibleScore_IsRejectedAndAudited(int seconds, long score, string expectedReason)
    {
        var (status, match) = await PlayAsync(TimeSpan.FromSeconds(seconds), score);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(MatchStatus.Rejected, match.Status);
        Assert.Equal(expectedReason, match.RejectionReason);
        Assert.Equal(score, match.Score);
    }

    [Fact]
    public async Task Submit_Rejected_DoesNotRevealWhichRuleFailed()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var ticket = (await client.StartMatchAsync()).Ticket;
        factory.Clock.Advance(TimeSpan.FromSeconds(60));

        using var response = await client.PostScoreAsync(ticket, 999);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.DoesNotContain(ScorePlausibility.ScoreRateExceeded, body, StringComparison.Ordinal);
        Assert.DoesNotContain("600", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Submit_AfterRejection_TicketIsSpent()
    {
        // Otherwise a cheater could binary-search the limit with one ticket.
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var ticket = (await client.StartMatchAsync()).Ticket;
        factory.Clock.Advance(TimeSpan.FromSeconds(60));

        using var rejected = await client.PostScoreAsync(ticket, 10_000);
        using var retry = await client.PostScoreAsync(ticket, 1);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
    }

    private async Task<(HttpStatusCode Status, Match Match)> PlayAsync(TimeSpan duration, long score)
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var started = await client.StartMatchAsync();

        factory.Clock.Advance(duration);
        using var response = await client.PostScoreAsync(started.Ticket, score);

        var match = await factory.WithDbAsync(db => db.Matches.AsNoTracking().SingleAsync(m => m.Id == started.MatchId, Ct));
        return (response.StatusCode, match);
    }

    /// <summary>Test rules: 5 s to 10 min, 10 points per second, 5000 points at most.</summary>
    public sealed class RulesFactory : ScoreLogApiFactory
    {
        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>(base.Settings)
        {
            ["ScoreRules:MinMatchDuration"] = "00:00:05",
            ["ScoreRules:MaxMatchDuration"] = "00:10:00",
            ["ScoreRules:MaxPointsPerSecond"] = "10",
            ["ScoreRules:MaxScore"] = "5000",
        };
    }
}

using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ScoreLog.Api.Domain;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>Defences: ticket required, ticket integrity and ownership, single use (anti-replay).</summary>
public sealed class ScoreSubmissionTests(ScoreLogApiFactory factory) : IClassFixture<ScoreLogApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Long enough for the default plausibility rules to accept the small scores used here.</summary>
    private static readonly TimeSpan PlausibleDuration = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Submit_WithValidTicket_StoresAcceptedScore()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var match = await client.StartMatchAsync();
        factory.Clock.Advance(PlausibleDuration);

        using var response = await client.PostScoreAsync(match.Ticket, 100);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = await LoadMatchAsync(match.MatchId);
        Assert.Equal(MatchStatus.Accepted, stored.Status);
        Assert.Equal(100, stored.Score);
        Assert.Equal(factory.Clock.GetUtcNow(), stored.FinishedAt);
    }

    [Fact]
    public async Task Submit_WithoutAccessToken_Returns401()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var match = await client.StartMatchAsync();
        client.DefaultRequestHeaders.Authorization = null;

        using var response = await client.PostScoreAsync(match.Ticket, 10);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Submit_WithoutTicket_Returns400(string? ticket)
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();

        using var response = await client.PostScoreAsync(ticket, 10);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Submit_WithNegativeScore_Returns400AndKeepsTheTicketUsable()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var match = await client.StartMatchAsync();

        using var response = await client.PostScoreAsync(match.Ticket, -1);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(MatchStatus.Pending, (await LoadMatchAsync(match.MatchId)).Status);
    }

    [Fact]
    public async Task Submit_WithGarbageTicket_Returns403()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();

        using var response = await client.PostScoreAsync("not-a-ticket", 10);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Submit_WithTicketPointingToAnotherMatch_Returns403()
    {
        // Attacker edits the payload of a valid ticket to redeem a different match id.
        using var client = factory.CreateClient();
        var player = await client.RegisterAsync();
        var match = await client.StartMatchAsync();
        var parts = match.Ticket.Split('.');
        var payload = Base64UrlEncoder.Decode(parts[1]).Replace(match.MatchId.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal);
        var tampered = $"{parts[0]}.{Base64UrlEncoder.Encode(payload)}.{parts[2]}";

        using var response = await client.PostScoreAsync(tampered, 10);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.NotEqual(Guid.Empty, player.PlayerId);
    }

    [Fact]
    public async Task Submit_WithAccessTokenInsteadOfTicket_Returns403()
    {
        // Token confusion: the access token is a valid JWT from the same server, but not a ticket.
        using var client = factory.CreateClient();
        var player = await client.RegisterAsync();

        using var response = await client.PostScoreAsync(player.AccessToken, 10);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Submit_WithAnotherPlayersTicket_Returns403AndDoesNotBurnIt()
    {
        using var victim = factory.CreateClient();
        await victim.RegisterAsync();
        var victimMatch = await victim.StartMatchAsync();
        using var attacker = factory.CreateClient();
        await attacker.RegisterAsync();
        factory.Clock.Advance(PlausibleDuration);

        using var stolen = await attacker.PostScoreAsync(victimMatch.Ticket, 10);
        using var legit = await victim.PostScoreAsync(victimMatch.Ticket, 20);

        Assert.Equal(HttpStatusCode.Forbidden, stolen.StatusCode);
        Assert.Equal(HttpStatusCode.Created, legit.StatusCode);
        Assert.Equal(20, (await LoadMatchAsync(victimMatch.MatchId)).Score);
    }

    [Fact]
    public async Task Submit_WithExpiredTicket_Returns403()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var match = await client.StartMatchAsync();

        factory.Clock.Advance(match.TicketExpiresAt - match.StartedAt + TimeSpan.FromSeconds(1));

        using var response = await client.PostScoreAsync(match.Ticket, 10);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(MatchStatus.Pending, (await LoadMatchAsync(match.MatchId)).Status);
    }

    [Fact]
    public async Task Submit_SameTicketTwice_SecondIsRejectedAndFirstScoreKept()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var match = await client.StartMatchAsync();
        factory.Clock.Advance(PlausibleDuration);

        using var first = await client.PostScoreAsync(match.Ticket, 50);
        using var replay = await client.PostScoreAsync(match.Ticket, 5000);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Equal(50, (await LoadMatchAsync(match.MatchId)).Score);
    }

    [Fact]
    public async Task Submit_SameTicketConcurrently_ExactlyOneIsAccepted()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var match = await client.StartMatchAsync();
        factory.Clock.Advance(PlausibleDuration);

        // 20 simultaneous redemptions of one ticket, each with a different score.
        var responses = await Task.WhenAll(Enumerable.Range(1, 20).Select(i => client.PostScoreAsync(match.Ticket, i)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        var stored = await LoadMatchAsync(match.MatchId);
        Assert.Equal(MatchStatus.Accepted, stored.Status);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private Task<Match> LoadMatchAsync(Guid id) =>
        factory.WithDbAsync(db => db.Matches.AsNoTracking().SingleAsync(m => m.Id == id, Ct));
}

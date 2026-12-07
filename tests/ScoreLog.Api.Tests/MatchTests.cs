using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using ScoreLog.Api.Domain;
using ScoreLog.Api.Security;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>Starting a match: server-side clock and the signed ticket.</summary>
public sealed class MatchTests(ScoreLogApiFactory factory) : IClassFixture<ScoreLogApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StartMatch_WithoutAccessToken_Returns401()
    {
        using var client = factory.CreateClient();

        using var response = await client.PostStartMatchAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task StartMatch_ReturnsTicketBoundToThePlayerAndTheMatch()
    {
        using var client = factory.CreateClient();
        var player = await client.RegisterAsync();

        var match = await client.StartMatchAsync();

        var ticket = new JsonWebToken(match.Ticket);
        Assert.Equal(MatchTicketService.TokenType, ticket.Typ);
        Assert.Equal("scorelog-match-ticket", Assert.Single(ticket.Audiences));
        Assert.Equal(player.PlayerId.ToString(), ticket.Subject);
        Assert.Equal(match.MatchId.ToString(), ticket.GetClaim(MatchTicketService.MatchIdClaim).Value);
    }

    [Fact]
    public async Task StartMatch_UsesServerClock_IgnoringAnyClientSuppliedStartTime()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();
        var serverNow = factory.Clock.GetUtcNow();

        // A cheater claims the match started an hour ago, to make a huge score look plausible.
        using var response = await client.PostAsJsonAsync(
            "/matches", new { startedAt = serverNow.AddHours(-1) }, Ct);
        var match = await response.Content.ReadFromJsonAsync<Matches.StartMatchResponse>(Ct);

        var stored = await factory.WithDbAsync(db => db.Matches.SingleAsync(m => m.Id == match!.MatchId, Ct));
        Assert.Equal(serverNow, stored.StartedAt);
        Assert.Equal(MatchStatus.Pending, stored.Status);
    }
}

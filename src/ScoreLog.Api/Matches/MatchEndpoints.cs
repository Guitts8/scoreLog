using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using ScoreLog.Api.Data;
using ScoreLog.Api.Domain;
using ScoreLog.Api.Security;

namespace ScoreLog.Api.Matches;

/// <summary>Response of <c>POST /matches</c>.</summary>
/// <param name="MatchId">Server-generated match id.</param>
/// <param name="Ticket">Signed ticket to send back with the score.</param>
/// <param name="StartedAt">Server time at which the match started.</param>
/// <param name="TicketExpiresAt">After this instant the ticket can no longer be redeemed.</param>
public sealed record StartMatchResponse(Guid MatchId, string Ticket, DateTimeOffset StartedAt, DateTimeOffset TicketExpiresAt);

/// <summary>Match lifecycle endpoints.</summary>
public static class MatchEndpoints
{
    /// <summary>Maps the match endpoints.</summary>
    public static IEndpointRouteBuilder MapMatchEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/matches", StartAsync)
            .RequireAuthorization()
            .RequireRateLimiting(RateLimiting.PlayerPolicy)
            .WithName("StartMatch")
            .WithSummary("Starts a match on the server clock and returns its signed ticket.");
        return routes;
    }

    /// <summary>
    /// Starts a match. The request has no body on purpose: the start time comes from the server clock,
    /// so a client cannot claim it has been playing for longer than it has.
    /// </summary>
    public static async Task<Results<Created<StartMatchResponse>, UnauthorizedHttpResult>> StartAsync(
        ClaimsPrincipal user,
        ScoreLogDbContext db,
        MatchTicketService tickets,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(tickets);
        ArgumentNullException.ThrowIfNull(clock);

        var playerId = user.GetPlayerId();
        if (playerId is null || !await db.Players.AnyAsync(p => p.Id == playerId, cancellationToken))
        {
            return TypedResults.Unauthorized();
        }

        var now = clock.GetUtcNow();
        var match = new Match
        {
            Id = Guid.CreateVersion7(now),
            PlayerId = playerId.Value,
            StartedAt = now,
            Status = MatchStatus.Pending,
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync(cancellationToken);

        var (ticket, expiresAt) = tickets.Issue(match);
        return TypedResults.Created(
            (string?)null,
            new StartMatchResponse(match.Id, ticket, match.StartedAt, expiresAt));
    }
}

using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using ScoreLog.Api.Data;
using ScoreLog.Api.Domain;
using ScoreLog.Api.Security;

namespace ScoreLog.Api.Scores;

/// <summary>Request body of <c>POST /scores</c>.</summary>
/// <param name="Ticket">The ticket returned by <c>POST /matches</c>.</param>
/// <param name="Score">Final score of the match.</param>
public sealed record SubmitScoreRequest(string? Ticket, long? Score);

/// <summary>Response of an accepted <c>POST /scores</c>.</summary>
/// <param name="MatchId">The finished match.</param>
/// <param name="Score">The accepted score.</param>
public sealed record SubmitScoreResponse(Guid MatchId, long Score);

/// <summary>Score submission.</summary>
public static partial class ScoreEndpoints
{
    /// <summary>Maps the score endpoints.</summary>
    public static IEndpointRouteBuilder MapScoreEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/scores", SubmitAsync)
            .RequireAuthorization()
            .RequireRateLimiting(RateLimiting.PlayerPolicy)
            .WithName("SubmitScore")
            .WithSummary("Finishes a match by redeeming its ticket with the final score.");
        return routes;
    }

    /// <summary>
    /// Redeems a match ticket. Order of checks: shape of the request, ticket signature, ticket owner,
    /// plausibility of the score, then the single atomic state change that makes the ticket single-use.
    /// </summary>
    public static async Task<Results<Created<SubmitScoreResponse>, ValidationProblem, ProblemHttpResult>> SubmitAsync(
        SubmitScoreRequest request,
        ClaimsPrincipal user,
        ScoreLogDbContext db,
        MatchTicketService tickets,
        ScorePlausibility plausibility,
        TimeProvider clock,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(tickets);
        ArgumentNullException.ThrowIfNull(plausibility);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        var logger = loggerFactory.CreateLogger(typeof(ScoreEndpoints));

        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Ticket))
        {
            errors["ticket"] = ["A match ticket is required."];
        }

        if (request.Score is null or < 0)
        {
            errors["score"] = ["Score is required and cannot be negative."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var ticket = await tickets.ValidateAsync(request.Ticket!);
        if (ticket is null || ticket.PlayerId != user.GetPlayerId())
        {
            // Same answer for forged, expired and someone else's ticket: no hint about which check failed.
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Invalid match ticket.");
        }

        var score = request.Score!.Value;
        var now = clock.GetUtcNow();

        var startedAt = await db.Matches
            .Where(m => m.Id == ticket.MatchId && m.PlayerId == ticket.PlayerId && m.Status == MatchStatus.Pending)
            .Select(m => (DateTimeOffset?)m.StartedAt)
            .SingleOrDefaultAsync(cancellationToken);
        if (startedAt is null)
        {
            return AlreadyUsed();
        }

        // Duration from server timestamps only. StartedAt never changes, so evaluating before the update is safe.
        var verdict = plausibility.Evaluate(now - startedAt.Value, score);
        var newStatus = verdict.IsAccepted ? MatchStatus.Accepted : MatchStatus.Rejected;

        // The whole anti-replay defence is this WHERE clause: only a Pending match can change state, and
        // PostgreSQL row locking guarantees that, among concurrent submissions, exactly one sees it Pending.
        // A rejected score also spends the ticket, so a cheater cannot probe the limits by retrying it.
        var updated = await db.Matches
            .Where(m => m.Id == ticket.MatchId && m.PlayerId == ticket.PlayerId && m.Status == MatchStatus.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(m => m.Status, newStatus)
                    .SetProperty(m => m.Score, score)
                    .SetProperty(m => m.FinishedAt, now)
                    .SetProperty(m => m.RejectionReason, verdict.Reason),
                cancellationToken);

        if (updated == 0)
        {
            return AlreadyUsed();
        }

        if (!verdict.IsAccepted)
        {
            Log.ScoreRejected(logger, ticket.MatchId, ticket.PlayerId, score, verdict.Reason!);

            // Deliberately vague: telling the client which rule failed would help it tune the next fake score.
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Score rejected.");
        }

        return TypedResults.Created((string?)null, new SubmitScoreResponse(ticket.MatchId, score));
    }

    private static ProblemHttpResult AlreadyUsed() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This match ticket has already been used.");

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning,
            Message = "Rejected score {Score} for match {MatchId} of player {PlayerId}: {Reason}")]
        public static partial void ScoreRejected(ILogger logger, Guid matchId, Guid playerId, long score, string reason);
    }
}

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using ScoreLog.Api.Data;

namespace ScoreLog.Api.Leaderboard;

/// <summary>One leaderboard row.</summary>
/// <param name="Rank">1-based position.</param>
/// <param name="PlayerName">Display name (already restricted to a safe character set).</param>
/// <param name="Score">The player's best accepted score.</param>
/// <param name="AchievedAt">When that score was submitted.</param>
public sealed record LeaderboardEntry(int Rank, string PlayerName, long Score, DateTimeOffset AchievedAt);

/// <summary>Raw row returned by the leaderboard query.</summary>
internal sealed record LeaderboardRow(string PlayerName, long Score, DateTimeOffset AchievedAt);

/// <summary>Public leaderboard.</summary>
public static class LeaderboardEndpoints
{
    /// <summary>Default number of rows.</summary>
    public const int DefaultLimit = 10;

    /// <summary>Largest page a client may ask for.</summary>
    public const int MaxLimit = 100;

    /// <summary>Maps the leaderboard endpoint.</summary>
    public static IEndpointRouteBuilder MapLeaderboardEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/leaderboard", GetAsync)
            .AllowAnonymous()
            .WithName("GetLeaderboard")
            .WithSummary("Best accepted score per player, highest first; ties go to whoever got there first.");
        return routes;
    }

    /// <summary>Returns the top <paramref name="limit"/> players.</summary>
    public static async Task<Results<Ok<List<LeaderboardEntry>>, ValidationProblem>> GetAsync(
        ScoreLogDbContext db,
        CancellationToken cancellationToken,
        int limit = DefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (limit is < 1 or > MaxLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["limit"] = [$"Limit must be between 1 and {MaxLimit}."],
            });
        }

        // Only accepted matches count. DISTINCT ON keeps one row per player: the best score, earliest on ties.
        // The interpolated {limit} becomes a SQL parameter (SqlQuery takes a FormattableString), never text.
        var best = await db.Database
            .SqlQuery<LeaderboardRow>($"""
                SELECT p.name AS player_name, best.score, best.finished_at AS achieved_at
                FROM (
                    SELECT DISTINCT ON (m.player_id) m.player_id, m.score, m.finished_at
                    FROM matches AS m
                    WHERE m.status = 'Accepted'
                    ORDER BY m.player_id, m.score DESC, m.finished_at
                ) AS best
                JOIN players AS p ON p.id = best.player_id
                ORDER BY best.score DESC, best.finished_at, p.id
                LIMIT {limit}
                """)
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(best
            .Select((row, index) => new LeaderboardEntry(index + 1, row.PlayerName, row.Score, row.AchievedAt))
            .ToList());
    }
}

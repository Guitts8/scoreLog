namespace ScoreLog.Api.Domain;

/// <summary>Lifecycle of a match. A match leaves <see cref="Pending"/> exactly once.</summary>
public enum MatchStatus
{
    /// <summary>Started; its ticket has not been used yet.</summary>
    Pending = 0,

    /// <summary>Score submitted and accepted; counts for the leaderboard.</summary>
    Accepted = 1,

    /// <summary>Score submitted but refused by the plausibility rules; the ticket is spent.</summary>
    Rejected = 2,
}

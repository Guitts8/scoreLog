using Microsoft.Extensions.Options;

namespace ScoreLog.Api.Scores;

/// <summary>Outcome of a plausibility check.</summary>
/// <param name="IsAccepted">True if the score may enter the leaderboard.</param>
/// <param name="Reason">Machine-readable reason when rejected; stored for audit, never sent to the client.</param>
public readonly record struct ScoreVerdict(bool IsAccepted, string? Reason)
{
    /// <summary>The score is plausible.</summary>
    public static ScoreVerdict Accepted => new(true, null);

    /// <summary>The score is not plausible for this match.</summary>
    public static ScoreVerdict Rejected(string reason) => new(false, reason);
}

/// <summary>
/// Decides whether a score is possible for the time the match lasted. The duration comes only from server
/// timestamps (match start and submission), so the client cannot stretch it.
/// </summary>
public sealed class ScorePlausibility(IOptionsMonitor<ScoreRules> rules)
{
    /// <summary>Reason: submitted before the minimum match duration.</summary>
    public const string MatchTooShort = "match_too_short";

    /// <summary>Reason: submitted after the maximum match duration.</summary>
    public const string MatchTooLong = "match_too_long";

    /// <summary>Reason: above the absolute score ceiling.</summary>
    public const string ScoreAboveMaximum = "score_above_maximum";

    /// <summary>Reason: more points than the duration allows.</summary>
    public const string ScoreRateExceeded = "score_rate_exceeded";

    /// <summary>Evaluates <paramref name="score"/> for a match that lasted <paramref name="duration"/>.</summary>
    public ScoreVerdict Evaluate(TimeSpan duration, long score)
    {
        var current = rules.CurrentValue;

        if (duration < current.MinMatchDuration)
        {
            return ScoreVerdict.Rejected(MatchTooShort);
        }

        if (duration > current.MaxMatchDuration)
        {
            return ScoreVerdict.Rejected(MatchTooLong);
        }

        if (score > current.MaxScore)
        {
            return ScoreVerdict.Rejected(ScoreAboveMaximum);
        }

        var allowed = Math.Floor(current.MaxPointsPerSecond * duration.TotalSeconds);
        return score > allowed ? ScoreVerdict.Rejected(ScoreRateExceeded) : ScoreVerdict.Accepted;
    }
}

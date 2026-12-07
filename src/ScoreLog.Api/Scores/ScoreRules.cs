using System.ComponentModel.DataAnnotations;

namespace ScoreLog.Api.Scores;

/// <summary>
/// What a legitimate match can look like (configuration section <c>ScoreRules</c>). These are game-design
/// decisions, not security constants: tune them to the real game.
/// </summary>
public sealed class ScoreRules
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "ScoreRules";

    /// <summary>A match shorter than this is not a real match.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "1.00:00:00")]
    public TimeSpan MinMatchDuration { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A match longer than this is abandoned or stalled; its score is not accepted.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan MaxMatchDuration { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Fastest sustained scoring a skilled human can reach.</summary>
    [Range(0.001, 1_000_000)]
    public double MaxPointsPerSecond { get; set; } = 50;

    /// <summary>Absolute ceiling for a single match, whatever its duration.</summary>
    [Range(1, long.MaxValue)]
    public long MaxScore { get; set; } = 1_000_000;
}

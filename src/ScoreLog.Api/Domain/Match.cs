namespace ScoreLog.Api.Domain;

/// <summary>One play session, from the server-side start until the single score submission.</summary>
public sealed class Match
{
    /// <summary>Maximum length of <see cref="RejectionReason"/>.</summary>
    public const int RejectionReasonMaxLength = 64;

    /// <summary>Server-generated identifier, embedded in the match ticket.</summary>
    public Guid Id { get; init; }

    /// <summary>Owner of the match.</summary>
    public Guid PlayerId { get; init; }

    /// <summary>Navigation to the owner.</summary>
    public Player Player { get; init; } = null!;

    /// <summary>Server clock when the match was started. Never supplied by the client.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Server clock when the score was submitted.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>Submitted score, kept for rejected matches too (audit trail).</summary>
    public long? Score { get; set; }

    /// <summary>Current state; see <see cref="MatchStatus"/>.</summary>
    public MatchStatus Status { get; set; }

    /// <summary>Why the score was rejected. Stored for auditing, never returned to the client.</summary>
    public string? RejectionReason { get; set; }
}

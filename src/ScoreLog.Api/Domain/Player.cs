namespace ScoreLog.Api.Domain;

/// <summary>A guest player. Identity is the server-issued id, not the display name.</summary>
public sealed class Player
{
    /// <summary>Maximum display name length, in characters.</summary>
    public const int NameMaxLength = 16;

    /// <summary>Server-generated identifier; this is the JWT subject.</summary>
    public Guid Id { get; init; }

    /// <summary>Display name exactly as shown on the leaderboard.</summary>
    public required string Name { get; init; }

    /// <summary>Upper-case form of <see cref="Name"/>, used to make names unique regardless of case.</summary>
    public required string NormalizedName { get; init; }

    /// <summary>When the player was registered (server clock).</summary>
    public DateTimeOffset CreatedAt { get; init; }
}

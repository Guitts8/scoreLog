using System.Text.RegularExpressions;
using ScoreLog.Api.Domain;

namespace ScoreLog.Api.Players;

/// <summary>
/// Allowlist for display names. Names are shown to every visitor of the leaderboard, so anything outside
/// a small, boring character set is refused instead of being "cleaned up".
/// </summary>
public static partial class PlayerNameRules
{
    /// <summary>Minimum name length, in characters.</summary>
    public const int MinLength = 3;

    /// <summary>Human-readable description, returned in validation errors.</summary>
    public const string Description =
        "Use 3-16 characters: ASCII letters, digits, '_' or '-', with single spaces between words.";

    /// <summary>Returns true if <paramref name="name"/> is an acceptable display name.</summary>
    public static bool IsValid(string? name) =>
        name is not null
        && name.Length >= MinLength
        && name.Length <= Player.NameMaxLength // checked before the regex, so its input is always tiny
        && AllowedName().IsMatch(name);

    /// <summary>Key used for case-insensitive uniqueness ("Alice" and "ALICE" are the same name).</summary>
    public static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.ToUpperInvariant();
    }

    // \z (not $) so a trailing newline cannot sneak through: in .NET, $ also matches before a final '\n'.
    [GeneratedRegex(@"^[A-Za-z0-9_-]+(?: [A-Za-z0-9_-]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex AllowedName();
}

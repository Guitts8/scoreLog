using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;

namespace ScoreLog.Api.Security;

/// <summary>Helpers to read the authenticated player from the access token.</summary>
public static class ClaimsPrincipalExtensions
{
    /// <summary>The player id from the <c>sub</c> claim, or null if missing or malformed.</summary>
    public static Guid? GetPlayerId(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ? id : null;
    }
}

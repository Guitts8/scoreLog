using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ScoreLog.Api.Domain;

namespace ScoreLog.Api.Security;

/// <summary>Claims carried by a valid match ticket.</summary>
/// <param name="PlayerId">Player the match belongs to.</param>
/// <param name="MatchId">Match the ticket redeems.</param>
public sealed record MatchTicket(Guid PlayerId, Guid MatchId);

/// <summary>
/// Issues and verifies match tickets: short-lived tokens, signed by the server, that bind one match to one player.
/// The signature proves the server started the match; single use is enforced by the database, not by the ticket.
/// </summary>
public sealed class MatchTicketService(IOptions<TicketOptions> options, TimeProvider clock)
{
    /// <summary>JWT <c>typ</c> header of a ticket; access tokens use the default "JWT".</summary>
    public const string TokenType = "match-ticket+jwt";

    /// <summary>Claim holding the match id.</summary>
    public const string MatchIdClaim = "mid";

    private readonly JsonWebTokenHandler _handler = new();

    /// <summary>Creates a ticket for <paramref name="match"/>.</summary>
    public (string Ticket, DateTimeOffset ExpiresAt) Issue(Match match)
    {
        ArgumentNullException.ThrowIfNull(match);

        var settings = options.Value;
        var expiresAt = match.StartedAt + settings.Lifetime;
        var ticket = _handler.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = TokenType,
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            IssuedAt = match.StartedAt.UtcDateTime,
            NotBefore = match.StartedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, match.PlayerId.ToString()),
                new Claim(MatchIdClaim, match.Id.ToString()),
            ]),
            SigningCredentials = new SigningCredentials(settings.GetSecurityKey(), SecurityAlgorithms.HmacSha256),
        });

        return (ticket, expiresAt);
    }

    /// <summary>Verifies signature, type, issuer, audience and expiry. Returns null for any invalid ticket.</summary>
    public async Task<MatchTicket?> ValidateAsync(string ticket)
    {
        var settings = options.Value;
        var result = await _handler.ValidateTokenAsync(ticket, new TokenValidationParameters
        {
            ValidTypes = [TokenType],
            ValidIssuer = settings.Issuer,
            ValidAudience = settings.Audience,
            IssuerSigningKey = settings.GetSecurityKey(),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                // No clock skew: tickets are issued and checked by the same service.
                var now = clock.GetUtcNow().UtcDateTime;
                return expires is not null && now <= expires.Value && (notBefore is null || now >= notBefore.Value);
            },
        });

        if (!result.IsValid
            || !result.Claims.TryGetValue(JwtRegisteredClaimNames.Sub, out var sub)
            || !result.Claims.TryGetValue(MatchIdClaim, out var mid)
            || !Guid.TryParse(sub as string, out var playerId)
            || !Guid.TryParse(mid as string, out var matchId))
        {
            return null;
        }

        return new MatchTicket(playerId, matchId);
    }
}

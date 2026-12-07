using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ScoreLog.Api.Domain;

namespace ScoreLog.Api.Security;

/// <summary>Issues the access token (JWT) that identifies a player to the API.</summary>
public sealed class PlayerTokenIssuer(IOptions<JwtOptions> options, TimeProvider clock)
{
    private readonly JsonWebTokenHandler _handler = new();

    /// <summary>Creates a signed token for <paramref name="player"/>.</summary>
    public (string Token, DateTimeOffset ExpiresAt) Issue(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);

        var settings = options.Value;
        var now = clock.GetUtcNow();
        var expiresAt = now + settings.Lifetime;

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, player.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Name, player.Name),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            ]),
            SigningCredentials = new SigningCredentials(settings.GetSecurityKey(), SecurityAlgorithms.HmacSha256),
        });

        return (token, expiresAt);
    }
}

using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ScoreLog.Api.Security;

/// <summary>Settings for the player access token (configuration section <c>Jwt</c>).</summary>
public sealed class JwtOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Jwt";

    /// <summary>Value of the <c>iss</c> claim.</summary>
    [Required]
    public string Issuer { get; set; } = "scorelog";

    /// <summary>Value of the <c>aud</c> claim; distinct from the match ticket audience.</summary>
    [Required]
    public string Audience { get; set; } = "scorelog-api";

    /// <summary>HMAC key. Supply it through environment variables or a secret store, never appsettings.json.</summary>
    [SigningKey]
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>How long an access token stays valid.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "30.00:00:00")]
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The configured key as a symmetric security key.</summary>
    public SymmetricSecurityKey GetSecurityKey() => new(Encoding.UTF8.GetBytes(SigningKey));
}

using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ScoreLog.Api.Security;

/// <summary>Settings for match tickets (configuration section <c>Tickets</c>).</summary>
public sealed class TicketOptions
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "Tickets";

    /// <summary>Value of the <c>iss</c> claim.</summary>
    [Required]
    public string Issuer { get; set; } = "scorelog";

    /// <summary>Value of the <c>aud</c> claim. Different from the access token's, so one can never pass as the other.</summary>
    [Required]
    public string Audience { get; set; } = "scorelog-match-ticket";

    /// <summary>HMAC key; must differ from <see cref="JwtOptions.SigningKey"/>.</summary>
    [SigningKey]
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>
    /// How long a ticket can be redeemed after the match starts. A security bound (how long a leaked ticket is
    /// useful), independent from the game-design limits on match duration.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:10", "1.00:00:00")]
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The configured key as a symmetric security key.</summary>
    public SymmetricSecurityKey GetSecurityKey() => new(Encoding.UTF8.GetBytes(SigningKey));
}

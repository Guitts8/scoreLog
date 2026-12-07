using System.ComponentModel.DataAnnotations;

namespace ScoreLog.Api.Security;

/// <summary>A fixed window: at most <see cref="PermitLimit"/> requests per <see cref="Window"/>.</summary>
public sealed class FixedWindowSettings
{
    /// <summary>Requests allowed in one window.</summary>
    [Range(1, int.MaxValue)]
    public int PermitLimit { get; set; }

    /// <summary>Window length.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan Window { get; set; }
}

/// <summary>Rate limits (configuration section <c>RateLimits</c>).</summary>
public sealed class RateLimitSettings
{
    /// <summary>Configuration section name.</summary>
    public const string Section = "RateLimits";

    /// <summary>Every request from one client address (or IPv6 /64), whatever the endpoint.</summary>
    [Required]
    public FixedWindowSettings PerIp { get; set; } = new() { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) };

    /// <summary>New players from one client address: slows down mass account creation.</summary>
    [Required]
    public FixedWindowSettings Registration { get; set; } = new() { PermitLimit = 5, Window = TimeSpan.FromMinutes(10) };

    /// <summary>Match starts and score submissions per player, whatever address they come from.</summary>
    [Required]
    public FixedWindowSettings PerPlayer { get; set; } = new() { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) };
}

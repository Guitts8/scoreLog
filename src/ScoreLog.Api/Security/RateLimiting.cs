using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ScoreLog.Api.Security;

/// <summary>Rate limiting policies: one global limit per client address plus two named policies.</summary>
public sealed partial class RateLimiting(IOptions<RateLimitSettings> settings, ILogger<RateLimiting> logger)
    : IConfigureOptions<RateLimiterOptions>
{
    /// <summary>Policy for <c>POST /players</c>, partitioned by client address.</summary>
    public const string RegistrationPolicy = "registration";

    /// <summary>Policy for gameplay endpoints, partitioned by authenticated player.</summary>
    public const string PlayerPolicy = "player";

    /// <inheritdoc />
    public void Configure(RateLimiterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var limits = settings.Value;

        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = (context, _) =>
        {
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            LogRejected(logger, context.HttpContext.Request.Path, ClientKey(context.HttpContext));
            return ValueTask.CompletedTask;
        };

        // Applies to every request. Health probes are exempt so an orchestrator is never locked out.
        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            context.Request.Path.StartsWithSegments("/health")
                ? RateLimitPartition.GetNoLimiter("health")
                : FixedWindow($"ip:{ClientKey(context)}", limits.PerIp));

        options.AddPolicy(RegistrationPolicy, context => FixedWindow($"ip:{ClientKey(context)}", limits.Registration));

        // Keyed on the token's subject, not the address: rotating IPs (VPN, mobile network) does not reset it.
        options.AddPolicy(PlayerPolicy, context =>
            context.User.GetPlayerId() is { } playerId
                ? FixedWindow($"player:{playerId}", limits.PerPlayer)
                : FixedWindow($"anonymous:{ClientKey(context)}", limits.PerPlayer));
    }

    /// <summary>
    /// The partition key for a client address. IPv6 is grouped by /64 because a single subscriber usually
    /// controls a whole /64 and could otherwise get a fresh limit per address.
    /// </summary>
    /// <remarks>
    /// Uses the socket address. Behind a reverse proxy, configure forwarded headers with the proxy's address
    /// as trusted, or every client will share the proxy's limit (and X-Forwarded-For must never be trusted blindly).
    /// </remarks>
    public static string ClientKey(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4().ToString();
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            Array.Clear(bytes, 8, 8);
            return $"{new IPAddress(bytes)}/64";
        }

        return address.ToString();
    }

    private static RateLimitPartition<string> FixedWindow(string key, FixedWindowSettings window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = window.PermitLimit,
            Window = window.Window,
            QueueLimit = 0,
            AutoReplenishment = true,
        });

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rate limit hit on {Path} by {Client}")]
    private static partial void LogRejected(ILogger logger, PathString path, string client);
}

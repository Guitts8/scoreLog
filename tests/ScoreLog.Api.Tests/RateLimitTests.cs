using System.Net;
using Microsoft.AspNetCore.Http;
using ScoreLog.Api.Security;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>
/// Defence: rate limits per client address and per player. The class shares one host (and so one set of
/// counters); every test uses its own made-up addresses to stay independent.
/// </summary>
public sealed class RateLimitTests(RateLimitTests.LowLimitsFactory factory) : IClassFixture<RateLimitTests.LowLimitsFactory>
{
    private const int PerIp = 10;
    private const int Registrations = 3;
    private const int PerPlayer = 3;

    [Fact]
    public async Task PerIp_AfterLimit_Returns429WithRetryAfter_AndOtherAddressesAreUnaffected()
    {
        using var noisy = factory.CreateClientFrom("203.0.113.10");
        using var other = factory.CreateClientFrom("203.0.113.11");

        for (var i = 0; i < PerIp; i++)
        {
            using var allowed = await noisy.GetPathAsync("/leaderboard");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var blocked = await noisy.GetPathAsync("/leaderboard");
        using var unaffected = await other.GetPathAsync("/leaderboard");

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.NotNull(blocked.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, unaffected.StatusCode);
    }

    [Fact]
    public async Task PerIp_HealthProbeIsNeverLimited()
    {
        using var probe = factory.CreateClientFrom("203.0.113.20");

        for (var i = 0; i < PerIp * 2; i++)
        {
            using var response = await probe.GetPathAsync("/health");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task PerIp_IPv6AddressesInTheSame64AreOneClient()
    {
        // Rotating through addresses of one /64 must not yield fresh limits.
        for (var i = 1; i <= PerIp; i++)
        {
            using var client = factory.CreateClientFrom($"2001:db8:1:2::{i:x}");
            using var allowed = await client.GetPathAsync("/leaderboard");
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var sameNetwork = factory.CreateClientFrom("2001:db8:1:2:ffff::1");
        using var blocked = await sameNetwork.GetPathAsync("/leaderboard");

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task Registration_AfterLimit_Returns429()
    {
        using var client = factory.CreateClientFrom("203.0.113.30");

        for (var i = 0; i < Registrations; i++)
        {
            using var allowed = await client.PostRegisterAsync(ApiClientExtensions.UniqueName());
            Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        }

        using var blocked = await client.PostRegisterAsync(ApiClientExtensions.UniqueName());
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task PerPlayer_AfterLimit_Returns429_EvenFromANewAddress()
    {
        using var home = factory.CreateClientFrom("203.0.113.40");
        var player = await home.RegisterAsync();
        for (var i = 0; i < PerPlayer; i++)
        {
            using var allowed = await home.PostStartMatchAsync();
            Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        }

        using var vpn = factory.CreateClientFrom("198.51.100.40").UseToken(player.AccessToken);
        using var blocked = await vpn.PostStartMatchAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task PerPlayer_IsSeparateForEachPlayerOnTheSameAddress()
    {
        using var first = factory.CreateClientFrom("203.0.113.50");
        await first.RegisterAsync();
        for (var i = 0; i < PerPlayer; i++)
        {
            using var allowed = await first.PostStartMatchAsync();
            Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        }

        using var second = factory.CreateClientFrom("203.0.113.50");
        await second.RegisterAsync();
        using var response = await second.PostStartMatchAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:aa:bb:1:2:3:4", "2001:db8:aa:bb::/64")]
    public void ClientKey_NormalisesAddresses(string address, string expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);

        Assert.Equal(expected, RateLimiting.ClientKey(context));
    }

    /// <summary>Small limits with long windows, so nothing replenishes during a test run.</summary>
    public sealed class LowLimitsFactory : ScoreLogApiFactory
    {
        protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>(base.Settings)
        {
            ["RateLimits:PerIp:PermitLimit"] = PerIp.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RateLimits:PerIp:Window"] = "01:00:00",
            ["RateLimits:Registration:PermitLimit"] = Registrations.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RateLimits:Registration:Window"] = "01:00:00",
            ["RateLimits:PerPlayer:PermitLimit"] = PerPlayer.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["RateLimits:PerPlayer:Window"] = "01:00:00",
        };
    }
}

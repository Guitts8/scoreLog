using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using ScoreLog.Api.Data;

namespace ScoreLog.Api.Tests.Infrastructure;

/// <summary>
/// Boots the real API in memory against a real PostgreSQL server. Every factory instance (one per test
/// class) gets its own freshly migrated database, so test classes can run in parallel without sharing state.
/// </summary>
public class ScoreLogApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    /// <summary>Header the tests use to simulate different client IP addresses (see <see cref="TestClientIpFilter"/>).</summary>
    public const string ClientIpHeader = "X-Test-Client-Ip";

    private const string DefaultServerConnection = "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    private readonly string _serverConnection =
        Environment.GetEnvironmentVariable("SCORELOG_TEST_DB") ?? DefaultServerConnection;

    private readonly string _databaseName = $"scorelog_test_{Guid.NewGuid():N}";

    /// <summary>Controllable clock injected as the application's <see cref="TimeProvider"/>.</summary>
    /// <remarks>Starts at a whole microsecond, the precision PostgreSQL stores, so round-trips compare equal.</remarks>
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(DateTimeOffset.UtcNow.Ticks / 10 * 10, TimeSpan.Zero));

    /// <summary>Connection string of this factory's private database.</summary>
    public string ConnectionString => new NpgsqlConnectionStringBuilder(_serverConnection) { Database = _databaseName }.ConnectionString;

    /// <summary>Configuration values applied on top of appsettings.json. Override to tweak per test class.</summary>
    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["ConnectionStrings:Default"] = ConnectionString,
        ["Database:MigrateOnStartup"] = "false",
        ["Jwt:SigningKey"] = TestKeys.Jwt,
        ["Tickets:SigningKey"] = TestKeys.Ticket,
        // Generous limits by default: most tests send many requests from the same (fake) address.
        ["RateLimits:PerIp:PermitLimit"] = "1000000",
        ["RateLimits:Registration:PermitLimit"] = "1000000",
        ["RateLimits:PerPlayer:PermitLimit"] = "1000000",
    };

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ScoreLogDbContext>().Database.MigrateAsync();
    }

    /// <summary>Opens a short-lived DbContext to arrange or inspect data directly.</summary>
    public async Task<T> WithDbAsync<T>(Func<ScoreLogDbContext, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ScoreLogDbContext>());
    }

    /// <summary>Creates a client whose requests appear to come from <paramref name="ip"/>.</summary>
    public HttpClient CreateClientFrom(string ip)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(ClientIpHeader, ip);
        return client;
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseEnvironment("Testing");
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<IStartupFilter, TestClientIpFilter>();
        });
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        GC.SuppressFinalize(this);

        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(_serverConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)";
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// TestServer has no real socket, so RemoteIpAddress is null. This filter, registered only in tests,
    /// lets a test pick the client IP so per-IP behaviour can be exercised.
    /// </summary>
    private sealed class TestClientIpFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress =
                    context.Request.Headers.TryGetValue(ClientIpHeader, out var ip) && IPAddress.TryParse(ip, out var parsed)
                        ? parsed
                        : IPAddress.Loopback;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

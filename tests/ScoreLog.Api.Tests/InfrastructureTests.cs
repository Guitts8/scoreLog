using System.Net;
using Microsoft.EntityFrameworkCore;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

public sealed class InfrastructureTests(ScoreLogApiFactory factory) : IClassFixture<ScoreLogApiFactory>
{
    [Fact]
    public async Task Health_WithRealDatabase_ReportsHealthy()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Migrations_MatchTheModel()
    {
        // Fails if someone changed an entity but forgot to add a migration.
        var pending = await factory.WithDbAsync(db => Task.FromResult(db.Database.HasPendingModelChanges()));

        Assert.False(pending);
    }
}

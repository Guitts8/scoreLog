using System.Net;
using System.Net.Http.Json;
using ScoreLog.Api.Leaderboard;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>
/// The public ranking. Tests in this class share one database, so each test only looks at the rows of
/// the players it created.
/// </summary>
public sealed class LeaderboardTests(ScoreLogApiFactory factory) : IClassFixture<ScoreLogApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan MatchLength = TimeSpan.FromSeconds(60); // default rules allow 3000 points

    [Fact]
    public async Task Leaderboard_IsPublic()
    {
        using var anonymous = factory.CreateClient();

        using var response = await anonymous.GetPathAsync("/leaderboard");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Leaderboard_ShowsOnlyEachPlayersBestAcceptedScore_HighestFirst()
    {
        var alice = await NewPlayerAsync();
        var bob = await NewPlayerAsync();
        var cheater = await NewPlayerAsync();

        await PlayAsync(alice.Client, 100);
        await PlayAsync(alice.Client, 300);
        await PlayAsync(bob.Client, 200);
        await PlayAsync(cheater.Client, 999_999, expected: HttpStatusCode.UnprocessableEntity);
        await cheater.Client.StartMatchAsync(); // pending, never finished

        var rows = await GetOwnRowsAsync(alice.Name, bob.Name, cheater.Name);

        Assert.Collection(rows,
            row => Assert.Equal((alice.Name, 300L), (row.PlayerName, row.Score)),
            row => Assert.Equal((bob.Name, 200L), (row.PlayerName, row.Score)));
        Assert.True(rows[0].Rank < rows[1].Rank);
    }

    [Fact]
    public async Task Leaderboard_OnTies_RanksWhoeverScoredFirst()
    {
        var early = await NewPlayerAsync();
        var late = await NewPlayerAsync();

        await PlayAsync(early.Client, 500);
        await PlayAsync(late.Client, 500);

        var rows = await GetOwnRowsAsync(early.Name, late.Name);

        Assert.Equal([early.Name, late.Name], rows.Select(r => r.PlayerName));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(LeaderboardEndpoints.MaxLimit + 1)]
    public async Task Leaderboard_WithOutOfRangeLimit_Returns400(int limit)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetPathAsync($"/leaderboard?limit={limit}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Leaderboard_RespectsLimit()
    {
        for (var i = 0; i < 3; i++)
        {
            await PlayAsync((await NewPlayerAsync()).Client, 10 + i);
        }

        using var client = factory.CreateClient();
        var rows = await client.GetFromJsonAsync<List<LeaderboardEntry>>("/leaderboard?limit=2", Ct);

        Assert.Equal([1, 2], rows!.Select(r => r.Rank));
    }

    private async Task<(HttpClient Client, string Name)> NewPlayerAsync()
    {
        var client = factory.CreateClient();
        var player = await client.RegisterAsync();
        return (client, player.Name);
    }

    private async Task PlayAsync(HttpClient client, long score, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var match = await client.StartMatchAsync();
        factory.Clock.Advance(MatchLength);
        using var response = await client.PostScoreAsync(match.Ticket, score);
        Assert.Equal(expected, response.StatusCode);
    }

    private async Task<List<LeaderboardEntry>> GetOwnRowsAsync(params string[] names)
    {
        using var client = factory.CreateClient();
        var rows = await client.GetFromJsonAsync<List<LeaderboardEntry>>(
            $"/leaderboard?limit={LeaderboardEndpoints.MaxLimit}", Ct);
        return [.. rows!.Where(r => names.Contains(r.PlayerName))];
    }
}

using System.Net.Http.Headers;
using System.Net.Http.Json;
using ScoreLog.Api.Matches;
using ScoreLog.Api.Players;
using ScoreLog.Api.Scores;

namespace ScoreLog.Api.Tests.Infrastructure;

/// <summary>Small helpers that keep the tests focused on behaviour rather than HTTP plumbing.</summary>
public static class ApiClientExtensions
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A fresh, valid display name (8 characters) so tests never collide.</summary>
    public static string UniqueName() => $"p_{Guid.NewGuid().ToString("N")[..6]}";

    public static Task<HttpResponseMessage> PostRegisterAsync(this HttpClient client, string? name) =>
        client.PostAsJsonAsync("/players", new RegisterPlayerRequest(name), Ct);

    /// <summary>Registers a new player and authenticates <paramref name="client"/> as that player.</summary>
    public static async Task<RegisterPlayerResponse> RegisterAsync(this HttpClient client, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var response = await client.PostRegisterAsync(name ?? UniqueName());
        response.EnsureSuccessStatusCode();
        var player = (await response.Content.ReadFromJsonAsync<RegisterPlayerResponse>(Ct))!;
        client.UseToken(player.AccessToken);
        return player;
    }

    public static Task<HttpResponseMessage> PostStartMatchAsync(this HttpClient client) =>
        client.PostAsync(new Uri("/matches", UriKind.Relative), content: null, Ct);

    /// <summary>Starts a match as the client's current player.</summary>
    public static async Task<StartMatchResponse> StartMatchAsync(this HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var response = await client.PostStartMatchAsync();
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<StartMatchResponse>(Ct))!;
    }

    public static Task<HttpResponseMessage> PostScoreAsync(this HttpClient client, string? ticket, long? score) =>
        client.PostAsJsonAsync("/scores", new SubmitScoreRequest(ticket, score), Ct);

    public static HttpClient UseToken(this HttpClient client, string token)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static Task<HttpResponseMessage> GetPathAsync(this HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative), Ct);
}

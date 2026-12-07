using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ScoreLog.Api.Players;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>Registration, access tokens, and the display-name allowlist (anti-XSS).</summary>
public sealed class PlayerTests(ScoreLogApiFactory factory) : IClassFixture<ScoreLogApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Register_WithValidName_ReturnsTokenThatIdentifiesThePlayer()
    {
        using var client = factory.CreateClient();

        var player = await client.RegisterAsync("Ana Lima-2");
        var me = await client.GetFromJsonAsync<PlayerResponse>("/players/me", Ct);

        Assert.Equal(player.PlayerId, me!.PlayerId);
        Assert.Equal("Ana Lima-2", me.Name);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x>")]
    [InlineData("a\"onmouseover=x")]
    [InlineData("javascript:x")]
    [InlineData("ab")]                    // too short
    [InlineData("seventeen_chars_x")]     // too long
    [InlineData(" leading")]
    [InlineData("trailing ")]
    [InlineData("two  spaces")]
    [InlineData("new\nline")]
    [InlineData("Name\n")]                // "$" in a regex would let this through
    [InlineData("zero​width")]       // invisible character
    [InlineData("Jоhn")]             // Cyrillic "o": looks like "John"
    [InlineData("")]
    [InlineData(null)]
    public async Task Register_WithUnsafeName_IsRejectedAndNothingIsStored(string? name)
    {
        using var client = factory.CreateClient();

        using var response = await client.PostRegisterAsync(name);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var stored = await factory.WithDbAsync(db => db.Players.AnyAsync(p => p.Name == name, Ct));
        Assert.False(stored);
    }

    [Fact]
    public async Task Register_SameNameWithDifferentCase_Returns409()
    {
        using var client = factory.CreateClient();
        var name = ApiClientExtensions.UniqueName();
        await client.RegisterAsync(name);

        using var response = await client.PostRegisterAsync(name.ToUpperInvariant());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Register_SameNameConcurrently_ExactlyOneSucceeds()
    {
        var name = ApiClientExtensions.UniqueName();
        var clients = Enumerable.Range(0, 8).Select(_ => factory.CreateClient()).ToList();

        var responses = await Task.WhenAll(clients.Select(c => c.PostRegisterAsync(name)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        foreach (var disposable in responses.Cast<IDisposable>().Concat(clients))
        {
            disposable.Dispose();
        }
    }

    [Fact]
    public async Task Me_WithoutToken_Returns401()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetPathAsync("/players/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithTamperedToken_Returns401()
    {
        using var client = factory.CreateClient();
        var player = await client.RegisterAsync();
        var parts = player.AccessToken.Split('.');
        // Swap the payload for one claiming to be someone else, keeping the original signature.
        var forgedPayload = Base64UrlEncoder.Encode(
            $"{{\"sub\":\"{Guid.NewGuid()}\",\"iss\":\"scorelog\",\"aud\":\"scorelog-api\",\"exp\":4102444800}}");
        client.UseToken($"{parts[0]}.{forgedPayload}.{parts[2]}");

        using var response = await client.GetPathAsync("/players/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithUnsignedAlgNoneToken_Returns401()
    {
        using var client = factory.CreateClient();
        var player = await client.RegisterAsync();
        var payload = player.AccessToken.Split('.')[1];
        client.UseToken($"{Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}")}.{payload}.");

        using var response = await client.GetPathAsync("/players/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithTokenSignedByAnotherKey_Returns401()
    {
        using var client = factory.CreateClient();
        var player = await client.RegisterAsync();
        var now = factory.Clock.GetUtcNow().UtcDateTime;
        var forged = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "scorelog",
            Audience = "scorelog-api",
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddHours(1),
            Claims = new Dictionary<string, object> { ["sub"] = player.PlayerId.ToString() },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes("attacker-chosen-key-0123456789abcdef")),
                SecurityAlgorithms.HmacSha256),
        });
        client.UseToken(forged);

        using var response = await client.GetPathAsync("/players/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithExpiredToken_Returns401()
    {
        using var client = factory.CreateClient();
        await client.RegisterAsync();

        factory.Clock.Advance(TimeSpan.FromDays(8)); // default lifetime is 7 days

        using var response = await client.GetPathAsync("/players/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

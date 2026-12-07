using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ScoreLog.Api.Data;
using ScoreLog.Api.Domain;
using ScoreLog.Api.Security;

namespace ScoreLog.Api.Players;

/// <summary>Request body of <c>POST /players</c>.</summary>
/// <param name="Name">Desired display name.</param>
public sealed record RegisterPlayerRequest(string? Name);

/// <summary>Response of <c>POST /players</c>.</summary>
/// <param name="PlayerId">Server-generated player id.</param>
/// <param name="Name">Registered display name.</param>
/// <param name="AccessToken">JWT to send as <c>Authorization: Bearer</c>.</param>
/// <param name="ExpiresAt">When the access token expires.</param>
public sealed record RegisterPlayerResponse(Guid PlayerId, string Name, string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>Response of <c>GET /players/me</c>.</summary>
/// <param name="PlayerId">Player id from the access token.</param>
/// <param name="Name">Display name.</param>
public sealed record PlayerResponse(Guid PlayerId, string Name);

/// <summary>Guest player registration.</summary>
public static class PlayerEndpoints
{
    /// <summary>Maps the player endpoints.</summary>
    public static IEndpointRouteBuilder MapPlayerEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/players", RegisterAsync)
            .RequireRateLimiting(RateLimiting.RegistrationPolicy)
            .WithName("RegisterPlayer")
            .WithSummary("Registers a guest player and returns an access token.");

        routes.MapGet("/players/me", GetCurrentAsync)
            .RequireAuthorization()
            .WithName("GetCurrentPlayer")
            .WithSummary("Returns the player identified by the access token.");
        return routes;
    }

    /// <summary>Registers a guest player with a unique display name.</summary>
    public static async Task<Results<Created<RegisterPlayerResponse>, ValidationProblem, ProblemHttpResult>> RegisterAsync(
        RegisterPlayerRequest request,
        ScoreLogDbContext db,
        PlayerTokenIssuer tokens,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(clock);

        if (!PlayerNameRules.IsValid(request.Name))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["name"] = [PlayerNameRules.Description],
            });
        }

        var now = clock.GetUtcNow();
        var player = new Player
        {
            Id = Guid.CreateVersion7(now),
            Name = request.Name!,
            NormalizedName = PlayerNameRules.Normalize(request.Name!),
            CreatedAt = now,
        };
        db.Players.Add(player);

        try
        {
            // No "check then insert": the unique index is the single source of truth, which also covers
            // two requests racing for the same name.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "That name is already taken.");
        }

        var (token, expiresAt) = tokens.Issue(player);
        return TypedResults.Created("/players/me", new RegisterPlayerResponse(player.Id, player.Name, token, expiresAt));
    }

    /// <summary>Returns the authenticated player; lets the game check that a stored token is still good.</summary>
    public static async Task<Results<Ok<PlayerResponse>, NotFound>> GetCurrentAsync(
        ClaimsPrincipal user,
        ScoreLogDbContext db,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(db);

        var playerId = user.GetPlayerId();
        var player = playerId is null
            ? null
            : await db.Players.AsNoTracking().SingleOrDefaultAsync(p => p.Id == playerId, cancellationToken);

        return player is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new PlayerResponse(player.Id, player.Name));
    }
}

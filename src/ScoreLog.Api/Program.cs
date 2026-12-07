using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ScoreLog.Api.Data;
using ScoreLog.Api.Leaderboard;
using ScoreLog.Api.Matches;
using ScoreLog.Api.Players;
using ScoreLog.Api.Scores;
using ScoreLog.Api.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddDbContext<ScoreLogDbContext>((services, options) =>
{
    var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString("Default")
        ?? throw new InvalidOperationException("Connection string 'ConnectionStrings:Default' is not configured.");
    options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
});

builder.Services.AddHealthChecks().AddDbContextCheck<ScoreLogDbContext>();

// Access tokens (JWT) identify the player.
builder.Services.AddOptions<JwtOptions>()
    .BindConfiguration(JwtOptions.Section)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton<PlayerTokenIssuer>();
builder.Services.ConfigureOptions<ConfigureJwtBearer>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddAuthorization();

// Match tickets prove that the server started a match. Separate key and audience from the access token.
builder.Services.AddOptions<TicketOptions>()
    .BindConfiguration(TicketOptions.Section)
    .ValidateDataAnnotations()
    .Validate<IOptions<JwtOptions>>(
        (tickets, jwt) => tickets.SigningKey != jwt.Value.SigningKey,
        "Tickets:SigningKey must be different from Jwt:SigningKey.")
    .ValidateOnStart();
builder.Services.AddSingleton<MatchTicketService>();

// Plausibility rules: game-design limits on what a real match can score.
builder.Services.AddOptions<ScoreRules>()
    .BindConfiguration(ScoreRules.Section)
    .ValidateDataAnnotations()
    .Validate(rules => rules.MinMatchDuration < rules.MaxMatchDuration,
        "ScoreRules:MinMatchDuration must be shorter than ScoreRules:MaxMatchDuration.")
    .Validate<IOptions<TicketOptions>>(
        (rules, tickets) => rules.MaxMatchDuration <= tickets.Value.Lifetime,
        "ScoreRules:MaxMatchDuration cannot exceed Tickets:Lifetime, or long matches could never be submitted.")
    .ValidateOnStart();
builder.Services.AddSingleton<ScorePlausibility>();

// Rate limiting: per client address for everything, per player for gameplay.
builder.Services.AddOptions<RateLimitSettings>()
    .BindConfiguration(RateLimitSettings.Section)
    .ValidateDataAnnotations()
    .Validate(limits => IsValid(limits.PerIp) && IsValid(limits.Registration) && IsValid(limits.PerPlayer),
        "Every RateLimits entry needs a positive PermitLimit and Window.")
    .ValidateOnStart();
builder.Services.AddRateLimiter(_ => { });
builder.Services.ConfigureOptions<RateLimiting>();

var app = builder.Build();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    // Convenient for local/dev containers. With several replicas, run migrations as a separate deploy step instead.
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<ScoreLogDbContext>().Database.MigrateAsync();
}

app.UseSecurityHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseAuthentication();
app.UseRateLimiter(); // after authentication, so the per-player policy can see who is calling
app.UseAuthorization();

// The leaderboard page: static files, also subject to the global rate limit.
app.UseDefaultFiles();
app.UseStaticFiles();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapHealthChecks("/health");
app.MapPlayerEndpoints();
app.MapMatchEndpoints();
app.MapScoreEndpoints();
app.MapLeaderboardEndpoints();

await app.RunAsync();

static bool IsValid(FixedWindowSettings window) => window.PermitLimit > 0 && window.Window > TimeSpan.Zero;

/// <summary>Entry point; declared partial so integration tests can reference it.</summary>
public partial class Program;

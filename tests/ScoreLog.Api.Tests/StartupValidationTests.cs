using Microsoft.Extensions.Options;
using ScoreLog.Api.Tests.Infrastructure;

namespace ScoreLog.Api.Tests;

/// <summary>Misconfiguration must stop the API at startup instead of running insecurely.</summary>
public sealed class StartupValidationTests
{
    [Theory]
    [InlineData("Jwt:SigningKey", "short")]
    [InlineData("Tickets:SigningKey", "")]
    [InlineData("Tickets:SigningKey", TestKeys.Jwt)] // same key for both token kinds
    [InlineData("ScoreRules:MinMatchDuration", "00:40:00")] // longer than the maximum
    [InlineData("ScoreRules:MaxMatchDuration", "02:00:00")] // longer than a ticket lives
    [InlineData("ScoreRules:MaxPointsPerSecond", "0")]
    public async Task Startup_WithUnsafeConfiguration_Fails(string key, string value)
    {
        await using var factory = new OverridingFactory(key, value);

        var error = Record.Exception(() => factory.CreateClient());

        // Startup can report several failures at once (the ticket check also looks at the JWT key, and a host
        // that fails to start may surface secondary errors while shutting down). What matters is that options
        // validation is among the reasons the API refused to start.
        Assert.NotNull(error);
        var failures = error is AggregateException aggregate ? aggregate.Flatten().InnerExceptions : [error];
        Assert.Contains(failures, failure => failure is OptionsValidationException);
        if (key.EndsWith("SigningKey", StringComparison.Ordinal) && value.Length > 0)
        {
            Assert.DoesNotContain(value, error.ToString(), StringComparison.Ordinal); // never echo secrets
        }
    }

    private sealed class OverridingFactory(string key, string value) : ScoreLogApiFactory
    {
        protected override IReadOnlyDictionary<string, string?> Settings =>
            new Dictionary<string, string?>(base.Settings) { [key] = value };
    }
}

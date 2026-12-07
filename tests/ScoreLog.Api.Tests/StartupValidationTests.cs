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
    public async Task Startup_WithUnsafeKeyConfiguration_Fails(string key, string value)
    {
        await using var factory = new OverridingFactory(key, value);

        var error = Record.Exception(() => factory.CreateClient());

        // Several option sets can fail at once (the ticket check also looks at the JWT key).
        var failures = error is AggregateException aggregate ? aggregate.InnerExceptions : [error!];
        Assert.All(failures, failure => Assert.IsType<OptionsValidationException>(failure));
        if (value.Length > 0)
        {
            Assert.DoesNotContain(value, error!.ToString(), StringComparison.Ordinal); // never echo secrets
        }
    }

    private sealed class OverridingFactory(string key, string value) : ScoreLogApiFactory
    {
        protected override IReadOnlyDictionary<string, string?> Settings =>
            new Dictionary<string, string?>(base.Settings) { [key] = value };
    }
}

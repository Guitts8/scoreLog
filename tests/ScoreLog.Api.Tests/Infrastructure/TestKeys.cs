namespace ScoreLog.Api.Tests.Infrastructure;

/// <summary>Throwaway signing keys used only by the test host.</summary>
public static class TestKeys
{
    public const string Jwt = "test-jwt-signing-key-0123456789abcdef0123";
    public const string Ticket = "test-ticket-signing-key-0123456789abcdef01";
}

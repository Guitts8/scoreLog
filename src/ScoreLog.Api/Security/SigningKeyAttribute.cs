using System.ComponentModel.DataAnnotations;
using System.Text;

namespace ScoreLog.Api.Security;

/// <summary>Requires an HMAC-SHA256 key of at least 256 bits (32 bytes of UTF-8).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class SigningKeyAttribute : ValidationAttribute
{
    /// <summary>Minimum key size in bytes.</summary>
    public const int MinimumBytes = 32;

    /// <summary>Creates the attribute with a message that never echoes the key itself.</summary>
    public SigningKeyAttribute()
        : base($"{{0}} must be at least {MinimumBytes} bytes long.")
    {
    }

    /// <inheritdoc />
    public override bool IsValid(object? value) =>
        value is string key && Encoding.UTF8.GetByteCount(key) >= MinimumBytes;
}

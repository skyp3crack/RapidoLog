using System.Security.Cryptography;
using System.Text;

namespace RapidoLog.Api.Security;

/// <summary>
/// HMAC-SHA256 signing scheme for the PayNet webhook.
/// Signed payload: "{unixTimestampSeconds}.{rawBody}". Header value: "sha256=&lt;hex&gt;".
/// </summary>
public static class WebhookSignature
{
    public const string SignatureHeader = "X-PayNet-Signature";
    public const string TimestampHeader = "X-PayNet-Timestamp";
    private const string Prefix = "sha256=";

    public static string Compute(string secret, string timestamp, ReadOnlySpan<byte> body)
    {
        var timestampBytes = Encoding.UTF8.GetBytes(timestamp + ".");
        var payload = new byte[timestampBytes.Length + body.Length];
        timestampBytes.CopyTo(payload, 0);
        body.CopyTo(payload.AsSpan(timestampBytes.Length));

        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload);
        return Prefix + Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Constant-time comparison so response timing never leaks the expected signature.</summary>
    public static bool IsValid(string secret, string timestamp, ReadOnlySpan<byte> body, string? providedSignature)
    {
        if (string.IsNullOrWhiteSpace(providedSignature) ||
            !providedSignature.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expected = Compute(secret, timestamp, body);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(providedSignature.ToLowerInvariant()));
    }
}

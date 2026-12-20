namespace RapidoLog.Api.Security;

public class PayNetWebhookOptions
{
    public const string SectionName = "PayNet:Webhook";

    /// <summary>Shared secret used to sign webhook bodies. Required; supply it via configuration or an environment variable, never source control.</summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>Maximum clock skew accepted between PayNet and this server (replay protection).</summary>
    public int ToleranceSeconds { get; set; } = 300;

    /// <summary>Webhook payloads are tiny; anything larger is rejected before it is buffered.</summary>
    public int MaxBodyBytes { get; set; } = 8 * 1024;
}

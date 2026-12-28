using Microsoft.Extensions.Options;

namespace RapidoLog.Api.Security;

/// <summary>Endpoint metadata: requests routed to an endpoint that carries it must be signed.</summary>
public sealed class SignedWebhookMetadata;

/// <summary>
/// Rejects any webhook call that is not signed with the shared PayNet secret, is stale,
/// or is oversized. Runs before model binding so unauthenticated bodies are never parsed.
/// </summary>
public class WebhookSignatureMiddleware
{
    private readonly RequestDelegate _next;
    private readonly PayNetWebhookOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<WebhookSignatureMiddleware> _logger;

    public WebhookSignatureMiddleware(
        RequestDelegate next,
        IOptions<PayNetWebhookOptions> options,
        TimeProvider time,
        ILogger<WebhookSignatureMiddleware> logger)
    {
        _next = next;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;

        if (request.ContentLength is > 0 && request.ContentLength > _options.MaxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var body = await ReadBoundedBodyAsync(request, _options.MaxBodyBytes, context.RequestAborted);
        if (body is null)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        var timestamp = request.Headers[WebhookSignature.TimestampHeader].ToString();
        var signature = request.Headers[WebhookSignature.SignatureHeader].ToString();

        if (!long.TryParse(timestamp, out var unixSeconds) ||
            Math.Abs(_time.GetUtcNow().ToUnixTimeSeconds() - unixSeconds) > _options.ToleranceSeconds ||
            !WebhookSignature.IsValid(_options.Secret, timestamp, body, signature))
        {
            // One generic response for every failure so callers cannot tell which check failed.
            _logger.LogWarning("Rejected PayNet webhook with missing, stale or invalid signature from {RemoteIp}",
                context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        // Hand the already-read body back to model binding.
        request.Body = new MemoryStream(body);
        await _next(context);
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpRequest request, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}

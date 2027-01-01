using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using RapidoLog.Api.Endpoints;
using RapidoLog.Api.Security;
using RapidoLog.Application.Shipments.Commands;

namespace RapidoLog.Api;

public static class RateLimitPolicies
{
    public const string CreateShipment = "FixedPolicy";
    public const string ReadShipment = "ReadPolicy";
    public const string Webhook = "WebhookPolicy";
}

/// <summary>The API's services and request pipeline, shared by Program.cs and the tests.</summary>
public static class ApiSetup
{
    public static IServiceCollection AddRapidoLogApi(this IServiceCollection services, IConfiguration configuration)
    {
        // Scan our Application layer for commands and queries
        services.AddMediatR(cfg =>
        {
            // MediatR is licensed separately from this repository. Keep a key out of git.
            cfg.LicenseKey = configuration["MediatR:LicenseKey"];
            cfg.RegisterServicesFromAssembly(typeof(CreateShipmentCommand).Assembly);
        });

        // SignalR for real-time shipment tracking
        services.AddSignalR();

        // Webhook signing configuration (shared secret with PayNet)
        services.Configure<PayNetWebhookOptions>(configuration.GetSection(PayNetWebhookOptions.SectionName));
        services.AddSingleton(TimeProvider.System);
        services.AddProblemDetails();

        // Rate limiting (limits abuse), partitioned per client IP,
        // so one noisy client cannot exhaust everyone else's quota.
        // Behind a reverse proxy, enable ForwardedHeaders first so RemoteIpAddress is the real client.
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Public shipment creation: 10 requests per 60 seconds
            AddPerIpWindow(options, RateLimitPolicies.CreateShipment, permitLimit: 10, queueLimit: 2);
            // Reads are cheap and clients refresh after reconnecting
            AddPerIpWindow(options, RateLimitPolicies.ReadShipment, permitLimit: 60, queueLimit: 0);
            // PayNet webhook: a bank legitimately sends bursts, but it is still capped
            AddPerIpWindow(options, RateLimitPolicies.Webhook, permitLimit: 60, queueLimit: 0);
        });

        return services;
    }

    public static void UseRapidoLogApi(this WebApplication app)
    {
        // Hide exception details outside Development (clients get a generic problem response)
        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler();
        }

        app.UseRateLimiter();

        // Authenticate the webhook (HMAC signature + timestamp + size cap) before anything parses its body
        // It follows the endpoint that routing matched, not the path text: routing also accepts
        // variants such as a trailing slash, which a string comparison would let through unsigned.
        app.UseWhen(
            ctx => ctx.GetEndpoint()?.Metadata.GetMetadata<SignedWebhookMetadata>() is not null,
            branch => branch.UseMiddleware<WebhookSignatureMiddleware>());

        app.MapShipmentEndpoints();
    }

    private static void AddPerIpWindow(RateLimiterOptions options, string policy, int permitLimit, int queueLimit) =>
        options.AddPolicy(policy, httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromSeconds(60),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = queueLimit
                }));
}

using System.Threading.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RapidoLog.Api.Hubs;
using RapidoLog.Api.Security;
using RapidoLog.Api.Validation;
using RapidoLog.Application.Shipments.Commands;
using RapidoLog.Infrastructure;
using RapidoLog.Infrastructure.Persistence; 

var builder = WebApplication.CreateBuilder(args);

//  Wire up our Architecture Layers
builder.Services.AddInfrastructure(builder.Configuration);

//  Scan our Application layer for those Commands we wrote
builder.Services.AddMediatR(cfg => 
    cfg.RegisterServicesFromAssembly(typeof(CreateShipmentCommand).Assembly));

//  Register SignalR for real-time shipment tracking
builder.Services.AddSignalR();

//  Webhook signing configuration (shared secret with PayNet)
builder.Services.Configure<PayNetWebhookOptions>(builder.Configuration.GetSection(PayNetWebhookOptions.SectionName));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();

if (string.IsNullOrWhiteSpace(builder.Configuration[$"{PayNetWebhookOptions.SectionName}:Secret"]))
{
    // Fail closed: never start with an unauthenticated payment webhook.
    throw new InvalidOperationException(
        "PayNet:Webhook:Secret is not configured. Set it via user-secrets, an environment variable " +
        "(PayNet__Webhook__Secret) or your secret store.");
}

//  Register Rate Limiting middleware (DDoS mitigation / RMiT compliance)
//  Limits are partitioned per client IP, so one noisy client cannot exhaust everyone else's quota.
//  Behind a reverse proxy, enable ForwardedHeaders first so RemoteIpAddress is the real client.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Public shipment creation: 10 requests per 60 seconds per client IP
    options.AddPolicy("FixedPolicy", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromSeconds(60),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 2
            }));

    // PayNet webhook: higher ceiling, because a bank legitimately sends bursts, but still capped
    options.AddPolicy("WebhookPolicy", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromSeconds(60),
                QueueLimit = 0
            }));
});

var app = builder.Build();

//this will auto create the database and tables on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

//  Hide exception details outside Development (clients get a generic problem response)
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler();
}

//  Activate Rate Limiting middleware in the pipeline
app.UseRateLimiter();

//  Authenticate the webhook (HMAC signature + timestamp + size cap) before anything parses its body
app.UseWhen(
    ctx => ctx.Request.Path.Equals("/api/webhooks/paynet", StringComparison.OrdinalIgnoreCase),
    branch => branch.UseMiddleware<WebhookSignatureMiddleware>());


// The Logistics Client requests a new shipment
app.MapPost("/api/shipments", async (CreateShipmentCommand command, IMediator mediator) =>
{
    var errors = RequestValidation.Validate(command);
    if (errors.Count > 0) return Results.ValidationProblem(errors);

    var paymentUrl = await mediator.Send(command);  // Send the command to Phase 3's CreateShipmentCommandHandler

    return Results.Ok(new 
    { 
        Message = "Shipment created successfully. Pending Payment.", 
        PayNetUrl = paymentUrl 
    });
}).RequireRateLimiting("FixedPolicy");

//  Bank Negara / PayNet sends us an asynchronous background update (The Webhook)
app.MapPost("/api/webhooks/paynet", async (ProcessPaymentWebHookCommand command, IMediator mediator, IHubContext<ShipmentTrackingHub> hubContext) =>
{
    var errors = RequestValidation.Validate(command);
    if (errors.Count > 0) return Results.ValidationProblem(errors);

    var outcome = await mediator.Send(command);  //  ProcessPaymentWebHookCommandHandler (The Saga)

    if (outcome == WebhookOutcome.Processed)
    {
        //  Broadcast real-time status update to connected frontend clients
        await hubContext.Clients.Group(command.PayNetReference).SendAsync("ShipmentStatusUpdated", new
        {
            Reference = command.PayNetReference,
            Status = command.Status,
            Timestamp = DateTime.UtcNow
        });

        return Results.Ok(new { Status = "Webhook processed and Saga updated." });
    }

    //  Acknowledge duplicates so PayNet stops retrying, but never broadcast them
    if (outcome == WebhookOutcome.AlreadyProcessed)
        return Results.Ok(new { Status = "Webhook already processed." });

    return Results.BadRequest(new { Error = "Invalid transaction reference or shipment not found." });
}).RequireRateLimiting("WebhookPolicy");

//  Map SignalR hub for real-time shipment tracking
app.MapHub<ShipmentTrackingHub>("/hubs/shipment-tracking");

app.Run();
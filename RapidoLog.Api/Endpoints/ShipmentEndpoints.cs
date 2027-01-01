using MediatR;
using Microsoft.AspNetCore.SignalR;
using RapidoLog.Api.Hubs;
using RapidoLog.Api.Security;
using RapidoLog.Api.Validation;
using RapidoLog.Application.Shipments.Commands;
using RapidoLog.Application.Shipments.Queries;

namespace RapidoLog.Api.Endpoints;

public record SimulatePaymentRequest(string Status);

public static class ShipmentEndpoints
{
    public static void MapShipmentEndpoints(this WebApplication app)
    {
        // The Logistics Client requests a new shipment
        app.MapPost("/api/shipments", async (CreateShipmentCommand command, IMediator mediator) =>
        {
            var errors = RequestValidation.Validate(command);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var created = await mediator.Send(command);

            return Results.Ok(new
            {
                Message = "Shipment created successfully. Pending Payment.",
                PayNetUrl = created.PaymentUrl,
                created.Shipment.PayNetReference,
                created.Shipment.TrackingNumber,
                created.Shipment.Origin,
                created.Shipment.Destination,
                created.Shipment.Status
            });
        }).RequireRateLimiting(RateLimitPolicies.CreateShipment);

        // Read one shipment. The unguessable payment reference is the only key, as there is no login yet.
        app.MapGet("/api/shipments/{payNetReference}", async (string payNetReference, IMediator mediator) =>
        {
            if (!RequestValidation.IsValidReference(payNetReference))
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["payNetReference"] = ["PayNetReference is malformed."]
                });

            var shipment = await mediator.Send(new GetShipmentQuery(payNetReference));
            return shipment is null ? Results.NotFound() : Results.Ok(shipment);
        }).RequireRateLimiting(RateLimitPolicies.ReadShipment);

        // Bank Negara / PayNet sends us an asynchronous background update (The Webhook)
        app.MapPost("/api/webhooks/paynet", async (ProcessPaymentWebHookCommand command, IMediator mediator, IHubContext<ShipmentTrackingHub> hubContext, ILoggerFactory loggers) =>
        {
            var errors = RequestValidation.Validate(command);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var outcome = await ProcessPaymentAsync(command, mediator, hubContext, loggers);

            return outcome switch
            {
                WebhookOutcome.Processed => Results.Ok(new { Status = "Webhook processed and Saga updated." }),
                // Acknowledge duplicates so PayNet stops retrying
                WebhookOutcome.AlreadyProcessed => Results.Ok(new { Status = "Webhook already processed." }),
                WebhookOutcome.RefundDue => Results.Ok(new { Status = "Payment received for a cancelled shipment. Marked for refund." }),
                _ => Results.BadRequest(new { Error = "Invalid transaction reference or shipment not found." })
            };
        }).RequireRateLimiting(RateLimitPolicies.Webhook)
          .WithMetadata(new SignedWebhookMetadata());

        // Stands in for the bank while developing: clients cannot sign webhooks without the secret.
        // Never mapped outside Development, because it lets anyone mark a payment as successful.
        if (app.Environment.IsDevelopment())
        {
            app.MapPost("/api/dev/shipments/{payNetReference}/payment", async (
                string payNetReference,
                SimulatePaymentRequest request,
                IMediator mediator,
                IHubContext<ShipmentTrackingHub> hubContext,
                ILoggerFactory loggers) =>
            {
                var command = new ProcessPaymentWebHookCommand(payNetReference, request.Status);
                var errors = RequestValidation.Validate(command);
                if (errors.Count > 0) return Results.ValidationProblem(errors);

                var outcome = await ProcessPaymentAsync(command, mediator, hubContext, loggers);
                if (outcome == WebhookOutcome.UnknownReference) return Results.NotFound();

                // Return the current state, whether this call or an earlier one decided it.
                return Results.Ok(await mediator.Send(new GetShipmentQuery(payNetReference)));
            }).RequireRateLimiting(RateLimitPolicies.Webhook);
        }

        // Real-time shipment tracking
        app.MapHub<ShipmentTrackingHub>("/hubs/shipment-tracking");
    }

    /// <summary>Runs the saga and tells tracking clients, but only about a change that really happened.</summary>
    private static async Task<WebhookOutcome> ProcessPaymentAsync(
        ProcessPaymentWebHookCommand command,
        IMediator mediator,
        IHubContext<ShipmentTrackingHub> hubContext,
        ILoggerFactory loggers)
    {
        var outcome = await mediator.Send(command);

        // Not broadcast: the shipment stays cancelled. Someone has to return the money.
        if (outcome == WebhookOutcome.RefundDue)
            loggers.CreateLogger("Payments").LogWarning(
                "Refund due: payment {Reference} succeeded after its shipment was cancelled.", command.PayNetReference);

        if (outcome == WebhookOutcome.Processed)
        {
            await hubContext.Clients.Group(command.PayNetReference).SendAsync("ShipmentStatusUpdated", new
            {
                Reference = command.PayNetReference,
                command.Status,
                Timestamp = DateTime.UtcNow
            });
        }

        return outcome;
    }
}

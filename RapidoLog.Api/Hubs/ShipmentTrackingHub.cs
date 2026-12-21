using Microsoft.AspNetCore.SignalR;
using RapidoLog.Api.Validation;

namespace RapidoLog.Api.Hubs;

/// <summary>
/// SignalR hub for real-time shipment tracking updates.
/// Frontend clients connect here to receive live status transitions
/// (e.g., PendingPayment → Paid → ReadyForDispatch) pushed from the Saga engine.
/// </summary>
public class ShipmentTrackingHub : Hub
{
    private readonly ILogger<ShipmentTrackingHub> _logger;

    public ShipmentTrackingHub(ILogger<ShipmentTrackingHub> logger)
    {
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        _logger.LogInformation("[SignalR] Client connected: {ConnectionId}", Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Allows a frontend client to subscribe to updates for a specific payment reference
    /// (the PayNet reference returned when the shipment was created).
    /// Usage: hub.invoke("TrackShipment", payNetReference)
    /// </summary>
    public async Task TrackShipment(string payNetReference)
    {
        // Group names come straight from the client: reject anything that is not a well-formed reference.
        if (!RequestValidation.IsValidReference(payNetReference))
        {
            throw new HubException("Invalid payment reference.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, payNetReference);
        _logger.LogInformation("[SignalR] Client {ConnectionId} now tracking {Reference}", Context.ConnectionId, payNetReference);
    }
}

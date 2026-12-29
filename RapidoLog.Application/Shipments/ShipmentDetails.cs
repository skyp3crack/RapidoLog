using RapidoLog.Domain.Entities;

namespace RapidoLog.Application.Shipments;

/// <summary>What API clients may see about a shipment. No internal IDs and no tenant.</summary>
public record ShipmentDetails(
    string PayNetReference,
    string TrackingNumber,
    string Origin,
    string Destination,
    string Status)
{
    public static ShipmentDetails From(Shipment shipment, string payNetReference) =>
        new(payNetReference, shipment.TrackingNumber, shipment.Origin, shipment.Destination, shipment.Status.ToString());
}

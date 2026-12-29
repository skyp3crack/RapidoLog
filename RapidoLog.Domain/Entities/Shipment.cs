using System;
using RapidoLog.Domain.Enums;

namespace RapidoLog.Domain.Entities;

public class Shipment
{
    public Guid Id { get; private set; } //Guid for tracking
    public string TrackingNumber { get; private set; } =string.Empty;
    public string Origin { get; private set; } = string.Empty;
    public string Destination { get; private set; } = string.Empty;
    public Guid TenantId { get; private set; }
    public ShipmentStatus Status { get; private set; }

    private Shipment (){} //constructor for entityframework
    public Shipment(string trackingNumber, string origin, string destination, Guid tenantId){

        if(string.IsNullOrWhiteSpace(trackingNumber)) throw new ArgumentException("Tracking Number Required");
        Id =Guid.NewGuid(); //generate random guid for the id
        TrackingNumber = trackingNumber;
        Origin=origin;
        Destination= destination;
        TenantId = tenantId;
        Status = ShipmentStatus.PendingPayment; // Default starting state
    }

    public void MarkAsPaid() => Move(from: ShipmentStatus.PendingPayment, to: ShipmentStatus.Paid);

    public void MarkAsReadyForDispatch() => Move(from: ShipmentStatus.Paid, to: ShipmentStatus.ReadyForDispatch);

    public void CancelShipment() => Move(from: ShipmentStatus.PendingPayment, to: ShipmentStatus.Cancelled);

    private void Move(ShipmentStatus from, ShipmentStatus to)
    {
        if (Status != from)
            throw new InvalidOperationException($"A shipment cannot go from {Status} to {to}.");
        Status = to;
    }
}

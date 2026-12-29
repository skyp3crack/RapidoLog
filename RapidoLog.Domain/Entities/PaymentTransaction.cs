//track handshake with Paynet/DuitNow

using System;
using RapidoLog.Domain.Enums;

namespace RapidoLog.Domain.Entities;

public class PaymentTransaction
{
    public Guid Id { get; private set; }
    public Guid ShipmentId { get; private set; }
    public decimal Amount { get; private set; }
    public string PayNetReference { get; private set; } =string.Empty;
    public PaymentStatus Status { get; private set; }

    private PaymentTransaction(){}

    public PaymentTransaction ( Guid shipmentId, decimal amount, string payNetReference)
    {

        if(amount <=0) throw new ArgumentException("Amount must be greater than zero");

        Id = Guid.NewGuid();
        ShipmentId = shipmentId;
        Amount = amount;
        PayNetReference = payNetReference;
        Status = PaymentStatus.Pending;
    }

    public void MarkAsSuccess() => Move(from: PaymentStatus.Pending, to: PaymentStatus.Success);

    public void MarkAsFailed() => Move(from: PaymentStatus.Pending, to: PaymentStatus.Failed);

    //The bank reported success after we had already cancelled, so the money has to go back.
    public void MarkAsRefundDue() => Move(from: PaymentStatus.Failed, to: PaymentStatus.RefundDue);

    private void Move(PaymentStatus from, PaymentStatus to)
    {
        if (Status != from)
            throw new InvalidOperationException($"A payment cannot go from {Status} to {to}.");
        Status = to;
    }
}

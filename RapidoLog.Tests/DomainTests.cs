using RapidoLog.Domain.Entities;
using RapidoLog.Domain.Enums;

namespace RapidoLog.Tests;

public sealed class DomainTests
{
    private static Shipment NewShipment() => new("MY-TEST0001", "Kuala Lumpur", "Petaling Jaya", Guid.NewGuid());
    private static PaymentTransaction NewPayment() => new(Guid.NewGuid(), 15.00m, "PAYNET-TEST");

    [Fact]
    public void Shipment_cannot_skip_payment()
    {
        var shipment = NewShipment();

        Assert.Throws<InvalidOperationException>(shipment.MarkAsReadyForDispatch);
        Assert.Equal(ShipmentStatus.PendingPayment, shipment.Status);
    }

    [Fact]
    public void Paid_shipment_cannot_be_cancelled_by_a_payment_result()
    {
        var shipment = NewShipment();
        shipment.MarkAsPaid();
        shipment.MarkAsReadyForDispatch();

        Assert.Throws<InvalidOperationException>(shipment.CancelShipment);
        Assert.Throws<InvalidOperationException>(shipment.MarkAsPaid);
    }

    [Fact]
    public void Resolved_payment_cannot_be_rewritten()
    {
        var succeeded = NewPayment();
        succeeded.MarkAsSuccess();

        Assert.Throws<InvalidOperationException>(succeeded.MarkAsFailed);
        Assert.Throws<InvalidOperationException>(succeeded.MarkAsRefundDue);
        Assert.Throws<InvalidOperationException>(NewPayment().MarkAsRefundDue);
    }
}

namespace RapidoLog.Domain.Enums;
public enum PaymentStatus
{
    Pending,
    Success,
    Failed,
    RefundDue //money arrived for a cancelled shipment. Keep new values last: stored as int.
}
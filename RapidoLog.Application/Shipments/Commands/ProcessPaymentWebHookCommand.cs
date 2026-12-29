using System;
using System.Threading; //threading is for async
using System.Threading.Tasks;
using MediatR;
using Microsoft.EntityFrameworkCore;
using RapidoLog.Application.Common.Interfaces;
using RapidoLog.Domain.Entities;
using RapidoLog.Domain.Enums;

namespace RapidoLog.Application.Shipments.Commands;

//The command where : the exactJSON payload PayNet will send to us
public record ProcessPaymentWebHookCommand(string PayNetReference, string Status) : IRequest<WebhookOutcome>;

//What happened to the webhook, so the API only broadcasts a change that really happened
public enum WebhookOutcome
{
    Processed,          //this call changed the shipment
    AlreadyProcessed,   //duplicate or late webhook, nothing changed
    RefundDue,          //success for a cancelled shipment: recorded so the money can be returned
    UnknownReference,   //no matching transaction or shipment
    InvalidStatus
}
// the handler: the saga decision engine checking the data and decide
public class ProcessPaymentWebHookCommandHandler : IRequestHandler<ProcessPaymentWebHookCommand,WebhookOutcome>
{
    private const int MaxAttempts = 3;

    private readonly IAppDbContext _context;

    public ProcessPaymentWebHookCommandHandler(IAppDbContext context)
    {
        _context = context ; //Inject real database context
    }

    public async Task<WebhookOutcome> Handle(ProcessPaymentWebHookCommand request, CancellationToken cancellationToken)
    {
        var isSuccess = request.Status.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase);
        if (!isSuccess && !request.Status.Equals("FAILED", StringComparison.OrdinalIgnoreCase))
            return WebhookOutcome.InvalidStatus; //unknown status must never cancel a shipment

        // Another webhook can save between our read and our write. Judge this one again against
        // what that webhook left behind: dropping it could lose a successful payment.
        for (var attempt = 1; ; attempt++)
        {
            //Find the transaction using the bank's reference number
            var transaction = await _context.PaymentTransactions
                .FirstOrDefaultAsync(t => t.PayNetReference == request.PayNetReference, cancellationToken);

            if (transaction == null)
                return WebhookOutcome.UnknownReference;

            //find the associated shipment
            var shipment = await _context.Shipments
                .FirstOrDefaultAsync(s => s.Id == transaction.ShipmentId, cancellationToken);

            if (shipment == null)
                return WebhookOutcome.UnknownReference;

            var outcome = Decide(shipment, transaction, isSuccess);
            if (outcome == WebhookOutcome.AlreadyProcessed)
                return outcome;

            try
            {
                await _context.SaveChangesAsync(cancellationToken); //save the final state
                return outcome;
            }
            // After the last attempt the exception escapes, so the bank gets an error and sends it again.
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                await _context.Shipments.Entry(shipment).ReloadAsync(cancellationToken);
                await _context.PaymentTransactions.Entry(transaction).ReloadAsync(cancellationToken);
            }
        }
    }

    private static WebhookOutcome Decide(Shipment shipment, PaymentTransaction transaction, bool isSuccess)
    {
        //IDEMPOTENCY CHECK: If it's already resolved, don't process it again
        if (shipment.Status != ShipmentStatus.PendingPayment)
        {
            var paidAfterCancel = isSuccess
                && shipment.Status == ShipmentStatus.Cancelled
                && transaction.Status == PaymentStatus.Failed;
            if (!paidAfterCancel)
                return WebhookOutcome.AlreadyProcessed;

            transaction.MarkAsRefundDue();
            return WebhookOutcome.RefundDue;
        }

        //Decision, success or fail
        if (isSuccess)
        {
            transaction.MarkAsSuccess();
            shipment.MarkAsPaid();
            shipment.MarkAsReadyForDispatch(); //trigger the logistics pipeline
        }
        else
        {
            transaction.MarkAsFailed();
            shipment.CancelShipment();
        }

        return WebhookOutcome.Processed;
    }
}

using System;
using System.Threading; //threading is for async
using System.Threading.Tasks;
using MediatR;
using Microsoft.EntityFrameworkCore;
using RapidoLog.Application.Common.Interfaces;
using RapidoLog.Domain.Enums;

namespace RapidoLog.Application.Shipments.Commands;

//The command where : the exactJSON payload PayNet will send to us
public record ProcessPaymentWebHookCommand(string PayNetReference, string Status) : IRequest<WebhookOutcome>;

//What happened to the webhook, so the API only broadcasts a change that really happened
public enum WebhookOutcome
{
    Processed,          //this call changed the shipment
    AlreadyProcessed,   //duplicate or late webhook, nothing changed
    UnknownReference,   //no matching transaction or shipment
    InvalidStatus
}
// the handler: the saga decision engine checking the data and decide
public class ProcessPaymentWebHookCommandHandler : IRequestHandler<ProcessPaymentWebHookCommand,WebhookOutcome>
{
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

        //IDEMPOTENCY CHECK: If it's already resolved, don't process it again
        if (shipment.Status != ShipmentStatus.PendingPayment)
            return WebhookOutcome.AlreadyProcessed;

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

        try
        {
            await _context.SaveChangesAsync(cancellationToken); //save the final state
        }
        catch (DbUpdateConcurrencyException)
        {
            //Another webhook resolved this shipment after we read it. First writer wins,
            //and the whole SaveChanges (shipment + transaction) is rolled back.
            return WebhookOutcome.AlreadyProcessed;
        }

        return WebhookOutcome.Processed;
    }
}

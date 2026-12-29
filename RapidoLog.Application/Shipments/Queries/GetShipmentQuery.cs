using MediatR;
using Microsoft.EntityFrameworkCore;
using RapidoLog.Application.Common.Interfaces;

namespace RapidoLog.Application.Shipments.Queries;

/// <summary>Looks a shipment up by its payment reference. Returns null when there is none.</summary>
public record GetShipmentQuery(string PayNetReference) : IRequest<ShipmentDetails?>;

public class GetShipmentQueryHandler : IRequestHandler<GetShipmentQuery, ShipmentDetails?>
{
    private readonly IAppDbContext _context;

    public GetShipmentQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<ShipmentDetails?> Handle(GetShipmentQuery request, CancellationToken cancellationToken)
    {
        // AsNoTracking: always read what is in the database, never an entity this request changed in memory.
        var transaction = await _context.PaymentTransactions
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.PayNetReference == request.PayNetReference, cancellationToken);

        if (transaction == null) return null;

        var shipment = await _context.Shipments
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == transaction.ShipmentId, cancellationToken);

        return shipment == null ? null : ShipmentDetails.From(shipment, transaction.PayNetReference);
    }
}

using System;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using RapidoLog.Application.Common.Interfaces;
using RapidoLog.Domain.Entities;

namespace RapidoLog.Application.Shipments.Commands;

public record CreateShipmentCommand(string Origin, string Destination, Guid TenantId) : IRequest<CreatedShipment>;

public record CreatedShipment(string PaymentUrl, ShipmentDetails Shipment);

public class CreateShipmentCommandHandler : IRequestHandler<CreateShipmentCommand, CreatedShipment>
{
    private readonly IAppDbContext _context;
    private readonly IPayNetService _payNetService;
    private readonly IAiRoutingService _aiRoutingService;

    public CreateShipmentCommandHandler(IAppDbContext context, IPayNetService payNetService, IAiRoutingService aiRoutingService)
    {
        _context = context;
        _payNetService = payNetService;
        _aiRoutingService = aiRoutingService; //injected AiRoutingService via Constructor
    }

    public async Task<CreatedShipment> Handle(CreateShipmentCommand request, CancellationToken cancellationToken)
    {
        var parsed = await _aiRoutingService.ExtractAddressAsync(request.Destination); //Extract structured address components from AI microservice
        // Keep what the sender typed if the parser is unavailable, rather than losing the order.
        var cleanDestination = parsed is null
            ? request.Destination
            : $"{parsed.Street}, {parsed.Postcode}, {parsed.City}, {parsed.State}"; //Malaysian address format

        var trackingNumber = $"MY-{Guid.NewGuid().ToString().Substring(0, 8).ToUpper()}";
        var shipment = new Shipment(trackingNumber, request.Origin,cleanDestination, request.TenantId);
        
        _context.Shipments.Add(shipment);

        // Fetch the payment link using our new Response class
        var payNetResponse = await _payNetService.GeneratePaymentLinkAsync(shipment.Id, 15.00m);

        var transaction = new PaymentTransaction(shipment.Id, 15.00m, payNetResponse.ReferenceId);
        _context.PaymentTransactions.Add(transaction);

        await _context.SaveChangesAsync(cancellationToken);

        // Return the payment link plus what the client needs to track the shipment
        return new CreatedShipment(payNetResponse.PaymentUrl, ShipmentDetails.From(shipment, payNetResponse.ReferenceId));
    }
}
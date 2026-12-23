using RapidoLog.Api.Validation;
using RapidoLog.Application.Shipments.Commands;

namespace RapidoLog.Tests;

public class RequestValidationTests
{
    [Theory]
    [InlineData("PAYNET-0A1B", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("has space", false)]
    [InlineData("semi;colon", false)]
    public void Reference_format(string? reference, bool valid) =>
        Assert.Equal(valid, RequestValidation.IsValidReference(reference));

    [Fact]
    public void Create_shipment_rejects_missing_fields() =>
        Assert.Equal(3, RequestValidation.Validate(new CreateShipmentCommand("", " ", Guid.Empty)).Count);

    [Fact]
    public void Create_shipment_accepts_good_input() =>
        Assert.Empty(RequestValidation.Validate(new CreateShipmentCommand("KL", "PJ", Guid.NewGuid())));

    [Fact]
    public void Webhook_rejects_unknown_status() =>
        Assert.Single(RequestValidation.Validate(new ProcessPaymentWebHookCommand("PAYNET-1", "CANCEL")));
}

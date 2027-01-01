using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RapidoLog.Application.Common.Interfaces;
using RapidoLog.Application.Shipments.Commands;
using RapidoLog.Infrastructure.Persistence;
using RapidoLog.Infrastructure.Services;

namespace RapidoLog.Tests;

public sealed class AddressParsingTests
{
    private const string Raw = "hantar ke blok A, jln pjs 10/32, 46150 pj";

    private static Task<StructuredAddress?> Parse(Func<HttpResponseMessage> respond)
    {
        var client = new HttpClient(new FakeHandler(respond)) { BaseAddress = new Uri("http://ai.test") };
        return new AiRoutingService(client, NullLogger<AiRoutingService>.Instance).ExtractAddressAsync(Raw);
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Complete_answer_is_used()
    {
        var parsed = await Parse(() => Json("""{"street":"Blok A","city":"Petaling Jaya","postcode":"46150","state":"Selangor"}"""));

        Assert.Equal(new StructuredAddress("Blok A", "Petaling Jaya", "46150", "Selangor"), parsed);
    }

    [Theory]
    [InlineData("""{"street":"Blok A"}""")]
    [InlineData("null")]
    [InlineData("not json")]
    public async Task Unusable_answer_gives_nothing(string body) =>
        Assert.Null(await Parse(() => Json(body)));

    [Fact]
    public async Task Server_error_gives_nothing() =>
        Assert.Null(await Parse(() => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

    [Fact]
    public async Task Unreachable_or_slow_parser_gives_nothing()
    {
        Assert.Null(await Parse(() => throw new HttpRequestException("refused")));
        Assert.Null(await Parse(() => throw new TaskCanceledException("timed out")));
    }

    [Fact]
    public async Task Shipment_keeps_the_typed_address_when_parsing_fails()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var handler = new CreateShipmentCommandHandler(db, new FixedPayNet(), new NoParse());

        var created = await handler.Handle(
            new CreateShipmentCommand("Kuala Lumpur", Raw, Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(Raw, created.Shipment.Destination);
    }

    private sealed class FakeHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }

    private sealed class NoParse : IAiRoutingService
    {
        public Task<StructuredAddress?> ExtractAddressAsync(string rawAddress) => Task.FromResult<StructuredAddress?>(null);
    }

    private sealed class FixedPayNet : IPayNetService
    {
        public Task<PayNetLinkResponse> GeneratePaymentLinkAsync(Guid shipmentId, decimal amount) =>
            Task.FromResult(new PayNetLinkResponse { ReferenceId = "PAYNET-TEST", PaymentUrl = "https://example.test/pay" });
    }
}

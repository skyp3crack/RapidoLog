using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RapidoLog.Application.Common.Interfaces;
using RapidoLog.Application.Shipments.Commands;
using RapidoLog.Domain.Entities;
using RapidoLog.Domain.Enums;
using RapidoLog.Infrastructure.Persistence;

namespace RapidoLog.Tests;

/// <summary>
/// Saga tests against in-memory SQLite: a real relational database, so concurrency
/// tokens and transactions behave as they would in production (unlike EF's InMemory provider).
/// </summary>
public sealed class SagaTests : IDisposable
{
    private const string Reference = "PAYNET-TEST";
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public SagaTests()
    {
        _connection.Open();
        using var db = NewContext();
        db.Database.EnsureCreated();

        var shipment = new Shipment("MY-TEST0001", "Kuala Lumpur", "Petaling Jaya", Guid.NewGuid());
        db.Shipments.Add(shipment);
        db.PaymentTransactions.Add(new PaymentTransaction(shipment.Id, 15.00m, Reference));
        db.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);

    private async Task<WebhookOutcome> Send(string status, string reference = Reference)
    {
        await using var db = NewContext();
        return await new ProcessPaymentWebHookCommandHandler(db)
            .Handle(new ProcessPaymentWebHookCommand(reference, status), CancellationToken.None);
    }

    private async Task AssertState(ShipmentStatus shipment, PaymentStatus payment)
    {
        await using var db = NewContext();
        Assert.Equal(shipment, (await db.Shipments.SingleAsync()).Status);
        Assert.Equal(payment, (await db.PaymentTransactions.SingleAsync()).Status);
    }

    [Theory]
    [InlineData("SUCCESS")]
    [InlineData("success")]
    public async Task Success_marks_shipment_ready_for_dispatch(string status)
    {
        Assert.Equal(WebhookOutcome.Processed, await Send(status));
        await AssertState(ShipmentStatus.ReadyForDispatch, PaymentStatus.Success);
    }

    [Fact]
    public async Task Failure_cancels_shipment()
    {
        Assert.Equal(WebhookOutcome.Processed, await Send("FAILED"));
        await AssertState(ShipmentStatus.Cancelled, PaymentStatus.Failed);
    }

    [Theory]
    [InlineData("SUCCESS")]
    [InlineData("FAILED")]
    public async Task Later_webhook_does_not_change_a_resolved_shipment(string second)
    {
        await Send("SUCCESS");

        Assert.Equal(WebhookOutcome.AlreadyProcessed, await Send(second));
        await AssertState(ShipmentStatus.ReadyForDispatch, PaymentStatus.Success);
    }

    [Fact]
    public async Task Unknown_reference_changes_nothing()
    {
        Assert.Equal(WebhookOutcome.UnknownReference, await Send("SUCCESS", "PAYNET-NOPE"));
        await AssertState(ShipmentStatus.PendingPayment, PaymentStatus.Pending);
    }

    [Fact]
    public async Task Unknown_status_changes_nothing()
    {
        Assert.Equal(WebhookOutcome.InvalidStatus, await Send("CANCEL"));
        await AssertState(ShipmentStatus.PendingPayment, PaymentStatus.Pending);
    }

    [Theory]
    // The loser is judged again, so a success that lost to a failure still records the refund.
    [InlineData("SUCCESS", "FAILED", WebhookOutcome.RefundDue, ShipmentStatus.Cancelled, PaymentStatus.RefundDue)]
    [InlineData("FAILED", "SUCCESS", WebhookOutcome.AlreadyProcessed, ShipmentStatus.ReadyForDispatch, PaymentStatus.Success)]
    [InlineData("SUCCESS", "SUCCESS", WebhookOutcome.AlreadyProcessed, ShipmentStatus.ReadyForDispatch, PaymentStatus.Success)]
    public async Task Concurrent_webhooks_first_writer_wins_and_the_loser_is_judged_again(
        string slow, string fast, WebhookOutcome expectedSlow, ShipmentStatus expectedShipment, PaymentStatus expectedPayment)
    {
        // The slow webhook reads the pending shipment, then the fast one completes before it saves.
        WebhookOutcome? fastOutcome = null;
        await using var db = NewContext();
        var racing = new RacingDbContext(db, async () => fastOutcome = await Send(fast));

        var slowOutcome = await new ProcessPaymentWebHookCommandHandler(racing)
            .Handle(new ProcessPaymentWebHookCommand(Reference, slow), CancellationToken.None);

        Assert.Equal(WebhookOutcome.Processed, fastOutcome);
        Assert.Equal(expectedSlow, slowOutcome);
        await AssertState(expectedShipment, expectedPayment);
    }

    [Fact]
    public async Task Success_after_cancellation_is_recorded_as_refund_due_once()
    {
        await Send("FAILED");

        Assert.Equal(WebhookOutcome.RefundDue, await Send("SUCCESS"));
        Assert.Equal(WebhookOutcome.AlreadyProcessed, await Send("SUCCESS"));
        Assert.Equal(WebhookOutcome.AlreadyProcessed, await Send("FAILED"));
        await AssertState(ShipmentStatus.Cancelled, PaymentStatus.RefundDue);
    }

    [Fact]
    public async Task Two_late_successes_at_once_record_one_refund()
    {
        await Send("FAILED");
        WebhookOutcome? fastOutcome = null;
        await using var db = NewContext();
        var racing = new RacingDbContext(db, async () => fastOutcome = await Send("SUCCESS"));

        var slowOutcome = await new ProcessPaymentWebHookCommandHandler(racing)
            .Handle(new ProcessPaymentWebHookCommand(Reference, "SUCCESS"), CancellationToken.None);

        Assert.Equal(WebhookOutcome.RefundDue, fastOutcome);
        Assert.Equal(WebhookOutcome.AlreadyProcessed, slowOutcome);
        await AssertState(ShipmentStatus.Cancelled, PaymentStatus.RefundDue);
    }

    /// <summary>Runs a competing operation just before the first SaveChanges, making the race deterministic.</summary>
    private sealed class RacingDbContext(AppDbContext inner, Func<Task> beforeSave) : IAppDbContext
    {
        public DbSet<Shipment> Shipments => inner.Shipments;
        public DbSet<PaymentTransaction> PaymentTransactions => inner.PaymentTransactions;

        private bool _raced;

        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (!_raced)
            {
                _raced = true;
                await beforeSave();
            }
            return await inner.SaveChangesAsync(cancellationToken);
        }
    }
}

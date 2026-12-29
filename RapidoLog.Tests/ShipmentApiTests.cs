using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RapidoLog.Api;
using RapidoLog.Api.Security;
using RapidoLog.Application.Common.Interfaces;
using RapidoLog.Infrastructure.Persistence;

namespace RapidoLog.Tests;

/// <summary>Runs the real endpoints and pipeline in memory, with SQLite and stand-in AI and PayNet services.</summary>
public sealed class ShipmentApiTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private WebApplication? _app;

    private async Task<HttpClient> Start(string environment = "Development")
    {
        _connection.Open();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Configuration["PayNet:Webhook:Secret"] = "test-secret";

        builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));
        builder.Services.AddScoped<IAppDbContext>(provider => provider.GetRequiredService<AppDbContext>());
        builder.Services.AddSingleton<IPayNetService, StubPayNet>();
        builder.Services.AddSingleton<IAiRoutingService, StubAi>();
        builder.Services.AddRapidoLogApi(builder.Configuration);

        _app = builder.Build();
        using (var scope = _app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        _app.UseRapidoLogApi();
        await _app.StartAsync();
        return _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        if (_app != null) await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static async Task<JsonElement> Create(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/shipments",
            new { origin = "Kuala Lumpur", destination = "Petaling Jaya", tenantId = Guid.NewGuid() });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Text(JsonElement json, string property) => json.GetProperty(property).GetString()!;

    private static Task<HttpResponseMessage> Pay(HttpClient client, string reference, string status) =>
        client.PostAsJsonAsync($"/api/dev/shipments/{reference}/payment", new { status });

    [Fact]
    public async Task Create_returns_what_a_client_needs_to_track_the_shipment()
    {
        var created = await Create(await Start());

        Assert.StartsWith("PAYNET-", Text(created, "payNetReference"));
        Assert.StartsWith("MY-", Text(created, "trackingNumber"));
        Assert.Equal("PendingPayment", Text(created, "status"));
        Assert.Contains("ref=", Text(created, "payNetUrl"));
    }

    [Fact]
    public async Task Read_returns_the_state_before_and_after_payment()
    {
        var client = await Start();
        var reference = Text(await Create(client), "payNetReference");

        var before = await client.GetFromJsonAsync<JsonElement>($"/api/shipments/{reference}");
        (await Pay(client, reference, "SUCCESS")).EnsureSuccessStatusCode();
        var after = await client.GetFromJsonAsync<JsonElement>($"/api/shipments/{reference}");

        Assert.Equal("PendingPayment", Text(before, "status"));
        Assert.Equal("ReadyForDispatch", Text(after, "status"));
        Assert.False(after.TryGetProperty("tenantId", out _));
        Assert.False(after.TryGetProperty("id", out _));
    }

    [Fact]
    public async Task Read_rejects_unknown_and_malformed_references()
    {
        var client = await Start();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/shipments/PAYNET-NOPE")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/shipments/bad%20ref")).StatusCode);
    }

    [Fact]
    public async Task A_second_simulated_payment_returns_the_first_result()
    {
        var client = await Start();
        var reference = Text(await Create(client), "payNetReference");
        await Pay(client, reference, "FAILED");

        var second = await Pay(client, reference, "SUCCESS");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("Cancelled", Text(await second.Content.ReadFromJsonAsync<JsonElement>(), "status"));
    }

    [Fact]
    public async Task Simulated_payment_validates_input()
    {
        var client = await Start();

        Assert.Equal(HttpStatusCode.BadRequest, (await Pay(client, "PAYNET-NOPE", "CANCEL")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Pay(client, "PAYNET-NOPE", "SUCCESS")).StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Simulated_payment_does_not_exist_outside_development(string environment)
    {
        var client = await Start(environment);
        var reference = Text(await Create(client), "payNetReference");

        Assert.Equal(HttpStatusCode.NotFound, (await Pay(client, reference, "SUCCESS")).StatusCode);
        var shipment = await client.GetFromJsonAsync<JsonElement>($"/api/shipments/{reference}");
        Assert.Equal("PendingPayment", Text(shipment, "status"));
    }

    [Fact]
    public async Task Tracking_clients_are_told_about_a_payment()
    {
        var client = await Start();
        var reference = Text(await Create(client), "payNetReference");
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var hub = new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/shipment-tracking", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _app!.GetTestServer().CreateHandler();
            })
            .Build();
        hub.On<JsonElement>("ShipmentStatusUpdated", update => received.TrySetResult(update));
        await hub.StartAsync();
        await hub.InvokeAsync("TrackShipment", reference);

        await Pay(client, reference, "SUCCESS");
        var update = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(reference, Text(update, "reference"));
        Assert.Equal("SUCCESS", Text(update, "status"));
    }

    // Routing is more forgiving than a string comparison, so every spelling that reaches the webhook must be signed.
    [Theory]
    [InlineData("/api/webhooks/paynet")]
    [InlineData("/api/webhooks/paynet/")]
    [InlineData("/API/Webhooks/PayNet/")]
    [InlineData("/api/webhooks/%70aynet")]
    public async Task Unsigned_webhook_is_rejected_however_the_path_is_written(string path)
    {
        var client = await Start("Production");
        var reference = Text(await Create(client), "payNetReference");

        var response = await client.PostAsJsonAsync(path, new { payNetReference = reference, status = "SUCCESS" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var shipment = await client.GetFromJsonAsync<JsonElement>($"/api/shipments/{reference}");
        Assert.Equal("PendingPayment", Text(shipment, "status"));
    }

    [Fact]
    public async Task Signed_webhook_is_accepted_end_to_end()
    {
        var client = await Start("Production");
        var reference = Text(await Create(client), "payNetReference");
        var body = JsonSerializer.Serialize(new { payNetReference = reference, status = "SUCCESS" });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paynet")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add(WebhookSignature.TimestampHeader, timestamp);
        request.Headers.Add(WebhookSignature.SignatureHeader,
            WebhookSignature.Compute("test-secret", timestamp, Encoding.UTF8.GetBytes(body)));

        (await client.SendAsync(request)).EnsureSuccessStatusCode();

        var shipment = await client.GetFromJsonAsync<JsonElement>($"/api/shipments/{reference}");
        Assert.Equal("ReadyForDispatch", Text(shipment, "status"));
    }

    [Fact]
    public async Task Signed_success_after_a_failure_is_accepted_but_not_announced()
    {
        var client = await Start("Production");
        var reference = Text(await Create(client), "payNetReference");
        await using var tracker = new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/shipment-tracking", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _app!.GetTestServer().CreateHandler();
            })
            .Build();
        var announced = new List<string>();
        tracker.On<JsonElement>("ShipmentStatusUpdated", update => announced.Add(Text(update, "status")));
        await tracker.StartAsync();
        await tracker.InvokeAsync("TrackShipment", reference);

        (await client.SendAsync(Signed(reference, "FAILED"))).EnsureSuccessStatusCode();
        var late = await client.SendAsync(Signed(reference, "SUCCESS"));
        await Task.Delay(500); // long enough for a wrong broadcast to arrive

        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        Assert.Contains("refund", await late.Content.ReadAsStringAsync());
        Assert.Equal(["FAILED"], announced);
        var shipment = await client.GetFromJsonAsync<JsonElement>($"/api/shipments/{reference}");
        Assert.Equal("Cancelled", Text(shipment, "status"));
    }

    private static HttpRequestMessage Signed(string reference, string status)
    {
        var body = JsonSerializer.Serialize(new { payNetReference = reference, status });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/paynet")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add(WebhookSignature.TimestampHeader, timestamp);
        request.Headers.Add(WebhookSignature.SignatureHeader,
            WebhookSignature.Compute("test-secret", timestamp, Encoding.UTF8.GetBytes(body)));
        return request;
    }

    private sealed class StubPayNet : IPayNetService
    {
        public Task<PayNetLinkResponse> GeneratePaymentLinkAsync(Guid shipmentId, decimal amount)
        {
            var reference = $"PAYNET-{shipmentId:N}";
            return Task.FromResult(new PayNetLinkResponse
            {
                ReferenceId = reference,
                PaymentUrl = $"https://example.test/pay?ref={reference}"
            });
        }
    }

    private sealed class StubAi : IAiRoutingService
    {
        public Task<StructuredAddress?> ExtractAddressAsync(string rawAddress) =>
            Task.FromResult<StructuredAddress?>(new StructuredAddress(rawAddress, "Petaling Jaya", "46150", "Selangor"));
    }
}

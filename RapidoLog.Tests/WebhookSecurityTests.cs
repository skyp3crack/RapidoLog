using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using RapidoLog.Api.Security;

namespace RapidoLog.Tests;

public class WebhookSecurityTests
{
    private const string Secret = "unit-test-secret";
    private const string Body = """{"payNetReference":"PAYNET-AB12","status":"SUCCESS"}""";

    private static string Now(int offsetSeconds = 0) =>
        DateTimeOffset.UtcNow.AddSeconds(offsetSeconds).ToUnixTimeSeconds().ToString();

    private static string Sign(string timestamp, string body, string secret = Secret) =>
        WebhookSignature.Compute(secret, timestamp, Encoding.UTF8.GetBytes(body));

    private static async Task<(HttpStatusCode Status, string Echo)> Post(string body, string? timestamp, string? signature)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.Configure<PayNetWebhookOptions>(o => o.Secret = Secret);
        builder.Services.AddSingleton(TimeProvider.System);

        await using var app = builder.Build();
        app.UseMiddleware<WebhookSignatureMiddleware>();
        // Echo the body to prove it is still readable after the middleware consumed it.
        app.Run(async context =>
            await context.Response.WriteAsync(await new StreamReader(context.Request.Body).ReadToEndAsync()));
        await app.StartAsync();

        var request = new HttpRequestMessage(HttpMethod.Post, "/")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (timestamp != null) request.Headers.Add(WebhookSignature.TimestampHeader, timestamp);
        if (signature != null) request.Headers.Add(WebhookSignature.SignatureHeader, signature);

        var response = await app.GetTestClient().SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Valid_signature_passes_and_body_is_preserved()
    {
        var ts = Now();
        var (status, echo) = await Post(Body, ts, Sign(ts, Body));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(Body, echo);
    }

    [Fact]
    public async Task Missing_headers_are_rejected() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Body, null, null)).Status);

    [Fact]
    public async Task Wrong_secret_is_rejected()
    {
        var ts = Now();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Body, ts, Sign(ts, Body, "other"))).Status);
    }

    [Fact]
    public async Task Tampered_body_is_rejected()
    {
        var ts = Now();
        var tampered = Body.Replace("SUCCESS", "FAILED");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(tampered, ts, Sign(ts, Body))).Status);
    }

    [Theory]
    [InlineData(-600)]
    [InlineData(600)]
    public async Task Timestamp_outside_tolerance_is_rejected(int offsetSeconds)
    {
        var ts = Now(offsetSeconds);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(Body, ts, Sign(ts, Body))).Status);
    }

    [Fact]
    public async Task Oversized_body_is_rejected()
    {
        var big = new string('a', 20_000);
        var ts = Now();
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Post(big, ts, Sign(ts, big))).Status);
    }
}

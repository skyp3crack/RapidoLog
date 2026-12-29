using Microsoft.EntityFrameworkCore;
using RapidoLog.Api;
using RapidoLog.Api.Security;
using RapidoLog.Infrastructure;
using RapidoLog.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

//  Wire up our Architecture Layers
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddRapidoLogApi(builder.Configuration);

if (string.IsNullOrWhiteSpace(builder.Configuration[$"{PayNetWebhookOptions.SectionName}:Secret"]))
{
    // Fail closed: never start with an unauthenticated payment webhook.
    throw new InvalidOperationException(
        "PayNet:Webhook:Secret is not configured. Set it via user-secrets, an environment variable " +
        "(PayNet__Webhook__Secret) or your secret store.");
}

var app = builder.Build();

//this will auto create the database and tables on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

app.UseRapidoLogApi();

app.Run();

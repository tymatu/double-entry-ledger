using Ledger.Api;
using Ledger.Application;
using Ledger.Infrastructure;
using Ledger.Infrastructure.Messaging;
using Ledger.Infrastructure.Persistence;
using Ledger.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Structured logging via Serilog, read from configuration.
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration.GetConnectionString("Ledger")!);

// Async money path: outbox dispatcher publishes, consumer posts.
var rabbitOptions = builder.Configuration.GetSection("RabbitMq").Get<RabbitMqOptions>() ?? new RabbitMqOptions();
builder.Services.AddMessaging(rabbitOptions);

// Background workers: scheduled reconciliation + activity simulator (when enabled).
var reconciliationOptions = builder.Configuration.GetSection("Reconciliation").Get<ReconciliationOptions>() ?? new ReconciliationOptions();
var simulatorOptions = builder.Configuration.GetSection("Simulator").Get<SimulatorOptions>() ?? new SimulatorOptions();
builder.Services.AddWorkers(reconciliationOptions, simulatorOptions);

builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

// Serialize enums as strings so the contract reads "User"/"Treasury", not 0/1.
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

var app = builder.Build();

// In development: migrate the schema and seed Treasury so the API is demo-ready in one command.
if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<LedgerDbContext>().Database.MigrateAsync();

    var currencies = app.Configuration.GetSection("Ledger:Currencies").Get<string[]>() ?? ["CZK", "EUR"];
    await scope.ServiceProvider.GetRequiredService<TreasurySeeder>().EnsureAsync(currencies);
}

app.UseSerilogRequestLogging();

app.MapOpenApi(); // machine-readable contract at /openapi/v1.json
app.MapHealthChecks("/health"); // used by compose healthcheck and tests
app.MapGet("/", () => "Ledger API");

app.MapLedgerEndpoints();

app.Run();

// Exposed so WebApplicationFactory<Program> can boot the app in E2E tests.
public partial class Program;

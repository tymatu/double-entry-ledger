using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

namespace Ledger.Api.E2ETests;

/// <summary>
/// Boots the real API in-process (the shipping <c>Program</c>) against the test containers, in Development so it
/// migrates, seeds Treasury, and runs the dispatcher and consumer — the whole pipeline, exercised over HTTP.
/// Overrides go through environment variables, not <c>ConfigureAppConfiguration</c>: <c>Program</c> reads config at
/// build time, before the test host's callbacks run, so only an early source like env vars is guaranteed to win.
/// </summary>
public sealed class LedgerApiFactory : WebApplicationFactory<Program>
{
    public const string ApiKey = "e2e-key";

    public LedgerApiFactory(E2EFixture fixture)
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Ledger", fixture.PostgresConnectionString);
        Environment.SetEnvironmentVariable("RabbitMq__Host", fixture.RabbitHost);
        Environment.SetEnvironmentVariable("RabbitMq__Port", fixture.RabbitPort.ToString());
        Environment.SetEnvironmentVariable("RabbitMq__Username", fixture.RabbitUser);
        Environment.SetEnvironmentVariable("RabbitMq__Password", fixture.RabbitPassword);
        Environment.SetEnvironmentVariable("Simulator__Enabled", "false");
        Environment.SetEnvironmentVariable("Ledger__ApiKey", ApiKey);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Development);
    }
}

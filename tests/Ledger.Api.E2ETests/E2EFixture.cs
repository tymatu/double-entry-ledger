using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace Ledger.Api.E2ETests;

/// <summary>
/// Brings up the real backing services for a full-stack end-to-end run: PostgreSQL and RabbitMQ. The API
/// itself is hosted in-process by <see cref="LedgerApiFactory"/> and pointed at these containers.
/// </summary>
public sealed class E2EFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:3.13-management").Build();

    public string PostgresConnectionString => _postgres.GetConnectionString();
    public string RabbitHost { get; private set; } = "localhost";
    public int RabbitPort { get; private set; }
    public string RabbitUser { get; private set; } = "guest";
    public string RabbitPassword { get; private set; } = "guest";

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _rabbit.StartAsync());

        var uri = new Uri(_rabbit.GetConnectionString());
        var credentials = uri.UserInfo.Split(':', 2);
        RabbitHost = uri.Host;
        RabbitPort = uri.Port;
        RabbitUser = Uri.UnescapeDataString(credentials[0]);
        RabbitPassword = Uri.UnescapeDataString(credentials[1]);
    }

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _rabbit.DisposeAsync();
    }
}

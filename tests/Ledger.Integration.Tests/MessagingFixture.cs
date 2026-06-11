using Ledger.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace Ledger.Integration.Tests;

/// <summary>
/// Spins up a real PostgreSQL <i>and</i> a real RabbitMQ once for the messaging tests. Each test gets a
/// fresh set of topology names (<see cref="CreateOptions"/>) so queues never leak between tests, while the
/// containers — the slow part — are shared.
/// </summary>
public sealed class MessagingFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:3.13-management").Build();

    public string ConnectionString => _postgres.GetConnectionString();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _rabbit.StartAsync());
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _rabbit.DisposeAsync();
    }

    public LedgerDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options;
        return new LedgerDbContext(options);
    }

    /// <summary>RabbitMQ settings pointing at the container, with a unique topology suffix to isolate a test.</summary>
    public RabbitMqOptions CreateOptions(string suffix)
    {
        var uri = new Uri(_rabbit.GetConnectionString());
        var credentials = uri.UserInfo.Split(':', 2);
        return new RabbitMqOptions
        {
            Host = uri.Host,
            Port = uri.Port,
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = Uri.UnescapeDataString(credentials[1]),
            Exchange = $"ledger.exchange.{suffix}",
            Queue = $"transfers.queue.{suffix}",
            RoutingKey = "transfer.requested",
            DeadLetterExchange = $"ledger.dlx.{suffix}",
            DeadLetterQueue = $"transfers.dlq.{suffix}",
            DeliveryLimit = 3,
            PrefetchCount = 10,
        };
    }
}

using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace Ledger.Integration.Tests;

/// <summary>
/// Spins up a real PostgreSQL container once per test class and applies the EF
/// migrations (schema + triggers). Tests run against the genuine database, not mocks.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16")
        .Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Connection string to the running container — for building a real DI provider in tests.</summary>
    public string ConnectionString => _container.GetConnectionString();

    public LedgerDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseNpgsql(_container.GetConnectionString())
            .Options;
        return new LedgerDbContext(options);
    }
}

using Ledger.Application;
using Ledger.Application.Accounts;
using Ledger.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.Integration.Tests;

/// <summary>Covers the admin-UI list endpoint: all accounts, including the seeded Treasury.</summary>
public sealed class AccountQueryTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await using var db = fixture.CreateContext();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE accounts, transactions, entries, outbox_messages, inbox_messages CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Listing_accounts_returns_user_accounts_and_the_treasury()
    {
        await using var provider = BuildProvider();

        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<TreasurySeeder>().EnsureAsync(["CZK"]);

        await CreateAsync(provider, "CZK", "alice");
        await CreateAsync(provider, "CZK", "bob");

        using var listScope = provider.CreateScope();
        var accounts = await listScope.ServiceProvider.GetRequiredService<ListAccountsHandler>().HandleAsync();

        accounts.Should().HaveCount(3);
        accounts.Select(a => a.Name).Should().Contain(["alice", "bob"]);
        accounts.Count(a => a.Type == Ledger.Domain.Accounts.AccountType.Treasury).Should().Be(1);
    }

    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(fixture.ConnectionString);
        return services.BuildServiceProvider();
    }

    private static async Task CreateAsync(IServiceProvider provider, string currency, string name)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<CreateAccountHandler>()
            .HandleAsync(new CreateAccountCommand(currency, name));
        result.IsSuccess.Should().BeTrue();
    }
}

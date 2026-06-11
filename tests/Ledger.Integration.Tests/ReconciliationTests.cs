using Ledger.Application;
using Ledger.Application.Accounts;
using Ledger.Application.Reconciliation;
using Ledger.Application.Transfers;
using Ledger.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.Integration.Tests;

/// <summary>
/// Reconciliation against a real PostgreSQL: after a mix of funding and transfers across two currencies,
/// every currency's entries sum to zero and no user account is negative.
/// </summary>
public sealed class ReconciliationTests(PostgresFixture fixture)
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
    public async Task Reconcile_after_load_reports_a_balanced_ledger()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");
        await SeedTreasuryAsync(provider, "EUR");

        // CZK: fund two accounts, move money between them.
        var czkA = await CreateAccountAsync(provider, "CZK", "czk-a");
        var czkB = await CreateAccountAsync(provider, "CZK", "czk-b");
        await PostAsync(provider, (await FundAsync(provider, czkA.Id, 1000, "CZK", "f-czk-a")).Value.TransactionId);
        await PostAsync(provider, (await FundAsync(provider, czkB.Id, 1000, "CZK", "f-czk-b")).Value.TransactionId);
        await PostAsync(provider, (await TransferAsync(provider, czkA.Id, czkB.Id, 250, "CZK", "t-czk")).Value.TransactionId);

        // EUR: fund one account.
        var eur = await CreateAccountAsync(provider, "EUR", "eur-a");
        await PostAsync(provider, (await FundAsync(provider, eur.Id, 500, "EUR", "f-eur")).Value.TransactionId);

        var report = await ReconcileAsync(provider);

        report.IsBalanced.Should().BeTrue();
        report.CurrencyBalances.Should().NotBeEmpty();
        report.CurrencyBalances.Should().OnlyContain(c => c.EntrySumMinor == 0); // each currency nets to zero
        report.CurrencyBalances.Select(c => c.Currency).Should().Contain(["CZK", "EUR"]);
        report.NegativeUserAccounts.Should().BeEmpty();
    }

    // --- helpers ---------------------------------------------------------------

    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(fixture.ConnectionString);
        return services.BuildServiceProvider();
    }

    private static async Task SeedTreasuryAsync(IServiceProvider provider, string currency)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<TreasurySeeder>().EnsureAsync([currency]);
    }

    private static async Task<AccountSummary> CreateAccountAsync(IServiceProvider provider, string currency, string name)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<CreateAccountHandler>()
            .HandleAsync(new CreateAccountCommand(currency, name));
        result.IsSuccess.Should().BeTrue();
        return result.Value;
    }

    private static async Task<Ledger.Domain.Common.Result<MovementOutcome>> FundAsync(
        IServiceProvider provider, Guid destination, long amount, string currency, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FundAccountHandler>()
            .HandleAsync(new FundAccountCommand(destination, amount, currency, key));
    }

    private static async Task<Ledger.Domain.Common.Result<MovementOutcome>> TransferAsync(
        IServiceProvider provider, Guid source, Guid destination, long amount, string currency, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<TransferHandler>()
            .HandleAsync(new TransferCommand(source, destination, amount, currency, key));
    }

    private static async Task PostAsync(IServiceProvider provider, Guid transactionId)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PostTransferService>()
            .ExecuteAsync(transactionId, Guid.NewGuid());
    }

    private static async Task<ReconciliationReport> ReconcileAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ReconcileHandler>().HandleAsync();
    }
}

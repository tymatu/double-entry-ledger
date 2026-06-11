using System.Collections.Concurrent;
using System.Diagnostics;
using Ledger.Application;
using Ledger.Application.Accounts;
using Ledger.Application.Transfers;
using Ledger.Domain.Common;
using Ledger.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Ledger.Integration.Tests;

/// <summary>
/// DB-contention throughput: 10 000 transfers draining one source account, so posting serialises on the source
/// row's <c>FOR UPDATE</c> lock. Drives <see cref="PostTransferService"/> directly (bypassing RabbitMQ) to measure
/// the locking floor; money is conserved and never oversells. Gated behind <c>LEDGER_LOADTEST=1</c> to keep the suite fast.
/// </summary>
public sealed class LoadTests(PostgresFixture fixture, ITestOutputHelper output)
    : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private const int Count = 10_000;

    public async Task InitializeAsync()
    {
        await using var db = fixture.CreateContext();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE accounts, transactions, entries, outbox_messages, inbox_messages CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [LoadTestFact]
    public async Task Ten_thousand_postings_under_db_contention_conserve_money()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");
        var source = await CreateAccountAsync(provider, "CZK", "load-source");
        var dest = await CreateAccountAsync(provider, "CZK", "load-dest");
        await PostAsync(provider, (await FundAsync(provider, source.Id, Count, "load-fund")).Value.TransactionId);

        var requestSw = Stopwatch.StartNew();
        var ids = new ConcurrentBag<Guid>();
        using (var gate = new SemaphoreSlim(64))
        {
            await Task.WhenAll(Enumerable.Range(0, Count).Select(async i =>
            {
                await gate.WaitAsync();
                try { ids.Add((await TransferAsync(provider, source.Id, dest.Id, 1, "load-" + i)).Value.TransactionId); }
                finally { gate.Release(); }
            }));
        }
        requestSw.Stop();

        var postSw = Stopwatch.StartNew();
        using (var gate = new SemaphoreSlim(64))
        {
            await Task.WhenAll(ids.Select(async id =>
            {
                await gate.WaitAsync();
                try { await PostAsync(provider, id); }
                finally { gate.Release(); }
            }));
        }
        postSw.Stop();

        (await BalanceAsync(provider, source.Id)).Should().Be(0);
        (await BalanceAsync(provider, dest.Id)).Should().Be(Count);
        (await GlobalEntrySumAsync(provider)).Should().Be(0);

        output.WriteLine(
            $"Requested {Count} in {requestSw.ElapsedMilliseconds} ms " +
            $"({Count * 1000.0 / requestSw.ElapsedMilliseconds:F0}/s); " +
            $"posted in {postSw.ElapsedMilliseconds} ms " +
            $"({Count * 1000.0 / postSw.ElapsedMilliseconds:F0}/s).");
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
        return (await scope.ServiceProvider.GetRequiredService<CreateAccountHandler>()
            .HandleAsync(new CreateAccountCommand(currency, name))).Value;
    }

    private static async Task<Result<MovementOutcome>> FundAsync(IServiceProvider provider, Guid dest, long amount, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FundAccountHandler>()
            .HandleAsync(new FundAccountCommand(dest, amount, "CZK", key));
    }

    private static async Task<Result<MovementOutcome>> TransferAsync(IServiceProvider provider, Guid source, Guid dest, long amount, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<TransferHandler>()
            .HandleAsync(new TransferCommand(source, dest, amount, "CZK", key));
    }

    private static async Task PostAsync(IServiceProvider provider, Guid transactionId)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PostTransferService>().ExecuteAsync(transactionId, Guid.NewGuid());
    }

    private static async Task<long> BalanceAsync(IServiceProvider provider, Guid accountId)
    {
        using var scope = provider.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<GetAccountBalanceHandler>().HandleAsync(accountId)).Value.BalanceMinor;
    }

    private static async Task<long> GlobalEntrySumAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
        return await db.Entries.Select(e => e.Amount.Amount).SumAsync();
    }
}

/// <summary>A fact that is reported as skipped (not passed) unless <c>LEDGER_LOADTEST=1</c>.</summary>
internal sealed class LoadTestFactAttribute : FactAttribute
{
    public LoadTestFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("LEDGER_LOADTEST") != "1")
            Skip = "Set LEDGER_LOADTEST=1 to run the 10 000-transfer measurement.";
    }
}

using System.Collections.Concurrent;
using Ledger.Application;
using Ledger.Application.Abstractions;
using Ledger.Application.Accounts;
using Ledger.Application.Transfers;
using Ledger.Domain;
using Ledger.Domain.Common;
using Ledger.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.Integration.Tests;

/// <summary>
/// Exercises the money path against a real PostgreSQL through the real DI graph: a movement is requested
/// (Pending + outbox, no balance change) and then posted via <see cref="PostTransferService"/> under pessimistic
/// locks — the pipeline's two steps, driven directly so the test doesn't depend on RabbitMQ.
/// </summary>
public sealed class LedgerMoneyMovementTests(PostgresFixture fixture)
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
    public async Task A_thousand_parallel_postings_never_oversell_and_conserve_money()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");

        var source = await CreateAccountAsync(provider, "CZK", "source");
        var dest = await CreateAccountAsync(provider, "CZK", "dest");

        const long funded = 600;
        const int attempts = 1000;

        var fund = await FundAsync(provider, source.Id, funded, "fund-source");
        await PostAsync(provider, fund.Value.TransactionId); // money exists only once the funding is posted

        // Request all transfers first: each becomes Pending (no funds check yet, all succeed).
        var transferIds = new ConcurrentBag<Guid>();
        using (var gate = new SemaphoreSlim(50))
        {
            await Task.WhenAll(Enumerable.Range(0, attempts).Select(async i =>
            {
                await gate.WaitAsync();
                try
                {
                    var requested = await TransferAsync(provider, source.Id, dest.Id, 1, "CZK", $"t-{i}");
                    requested.IsSuccess.Should().BeTrue();
                    transferIds.Add(requested.Value.TransactionId);
                }
                finally { gate.Release(); }
            }));
        }

        // Now post them all concurrently. The source row's FOR UPDATE lock serialises the funds
        // checks, so exactly `funded` can post and the rest fail — never an oversell.
        var outcomes = new ConcurrentBag<PostTransferResult>();
        using (var gate = new SemaphoreSlim(50))
        {
            await Task.WhenAll(transferIds.Select(async id =>
            {
                await gate.WaitAsync();
                try { outcomes.Add(await PostAsync(provider, id)); }
                finally { gate.Release(); }
            }));
        }

        outcomes.Count(o => o == PostTransferResult.Posted).Should().Be((int)funded);
        outcomes.Count(o => o == PostTransferResult.Failed).Should().Be(attempts - (int)funded);

        (await BalanceAsync(provider, source.Id)).Should().Be(0);
        (await BalanceAsync(provider, dest.Id)).Should().Be(funded);
        (await GlobalEntrySumAsync(provider)).Should().Be(0); // double-entry conservation
    }

    [Fact]
    public async Task Requesting_with_a_reused_idempotency_key_replays_and_conflicts_on_a_different_payload()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");
        var source = await CreateAccountAsync(provider, "CZK", "source");
        var dest = await CreateAccountAsync(provider, "CZK", "dest");
        await PostAsync(provider, (await FundAsync(provider, source.Id, 100, "fund-source")).Value.TransactionId);

        var first = await TransferAsync(provider, source.Id, dest.Id, 10, "CZK", "K1");
        var replay = await TransferAsync(provider, source.Id, dest.Id, 10, "CZK", "K1");

        first.IsSuccess.Should().BeTrue();
        replay.IsSuccess.Should().BeTrue();
        replay.Value.Replayed.Should().BeTrue();
        replay.Value.TransactionId.Should().Be(first.Value.TransactionId);

        // Same key, different payload -> conflict, no second transaction.
        var conflict = await TransferAsync(provider, source.Id, dest.Id, 20, "CZK", "K1");
        conflict.IsFailure.Should().BeTrue();
        conflict.Error.Code.Should().Be("Transfer.IdempotencyConflict");

        // Posting the one transaction moves the money exactly once.
        await PostAsync(provider, first.Value.TransactionId);
        (await BalanceAsync(provider, dest.Id)).Should().Be(10);
    }

    [Fact]
    public async Task Posting_the_same_message_twice_does_not_double_post()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");
        var source = await CreateAccountAsync(provider, "CZK", "source");
        var dest = await CreateAccountAsync(provider, "CZK", "dest");
        await PostAsync(provider, (await FundAsync(provider, source.Id, 100, "fund-source")).Value.TransactionId);

        var transfer = await TransferAsync(provider, source.Id, dest.Id, 30, "CZK", "K1");
        var messageId = Guid.NewGuid();

        var first = await PostAsync(provider, transfer.Value.TransactionId, messageId);
        var duplicate = await PostAsync(provider, transfer.Value.TransactionId, messageId); // redelivery

        first.Should().Be(PostTransferResult.Posted);
        duplicate.Should().Be(PostTransferResult.AlreadyProcessed);
        (await BalanceAsync(provider, dest.Id)).Should().Be(30); // posted once, not twice
    }

    [Fact]
    public async Task Entries_cannot_be_attached_to_a_non_posted_transaction()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");
        var source = await CreateAccountAsync(provider, "CZK", "s");
        var dest = await CreateAccountAsync(provider, "CZK", "d");

        // A requested-but-not-posted (Pending) transaction.
        var requested = await TransferAsync(provider, source.Id, dest.Id, 100, "CZK", "k1");
        var txId = requested.Value.TransactionId;

        await using var db = fixture.CreateContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($@"
            INSERT INTO entries (id, transaction_id, account_id, amount, currency, created_at) VALUES
              ({Guid.NewGuid()}, {txId}, {source.Id}, {-100L}, 'CZK', now()),
              ({Guid.NewGuid()}, {txId}, {dest.Id}, {100L}, 'CZK', now())");

        // Balanced and currency-correct, but the transaction is Pending — the deferred trigger rejects it at commit.
        var commit = async () => await tx.CommitAsync();
        await commit.Should().ThrowAsync<Npgsql.PostgresException>();
    }

    [Fact]
    public async Task A_treasury_account_cannot_take_part_in_a_plain_transfer()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");
        var user = await CreateAccountAsync(provider, "CZK", "user");
        var treasuryId = await TreasuryIdAsync(provider, "CZK");

        var result = await TransferAsync(provider, user.Id, treasuryId, 10, "CZK", "to-treasury");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Transfer.TreasuryNotAllowed");
    }

    [Fact]
    public async Task A_posted_transfer_records_a_debit_and_a_credit_entry()
    {
        await using var provider = BuildProvider();
        await SeedTreasuryAsync(provider, "CZK");
        var source = await CreateAccountAsync(provider, "CZK", "source");
        var dest = await CreateAccountAsync(provider, "CZK", "dest");

        await PostAsync(provider, (await FundAsync(provider, source.Id, 1000, "fund")).Value.TransactionId);
        await PostAsync(provider, (await TransferAsync(provider, source.Id, dest.Id, 250, "CZK", "move")).Value.TransactionId);

        (await BalanceAsync(provider, source.Id)).Should().Be(750);
        (await BalanceAsync(provider, dest.Id)).Should().Be(250);

        using var scope = provider.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<GetAccountEntriesHandler>().HandleAsync(source.Id);
        entries.Value.Select(e => e.AmountMinor).Should().BeEquivalentTo([1000L, -250L]);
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

    private static async Task<Result<MovementOutcome>> FundAsync(
        IServiceProvider provider, Guid destination, long amount, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FundAccountHandler>()
            .HandleAsync(new FundAccountCommand(destination, amount, "CZK", key));
    }

    private static async Task<Result<MovementOutcome>> TransferAsync(
        IServiceProvider provider, Guid source, Guid destination, long amount, string currency, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<TransferHandler>()
            .HandleAsync(new TransferCommand(source, destination, amount, currency, key));
    }

    private static async Task<PostTransferResult> PostAsync(
        IServiceProvider provider, Guid transactionId, Guid? messageId = null)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PostTransferService>()
            .ExecuteAsync(transactionId, messageId ?? Guid.NewGuid());
    }

    private static async Task<long> BalanceAsync(IServiceProvider provider, Guid accountId)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<GetAccountBalanceHandler>().HandleAsync(accountId);
        return result.Value.BalanceMinor;
    }

    private static async Task<Guid> TreasuryIdAsync(IServiceProvider provider, string currency)
    {
        using var scope = provider.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<ILedgerRepository>();
        var treasury = await repo.FindTreasuryAsync(Currency.Create(currency).Value);
        treasury.Should().NotBeNull();
        return treasury!.Id.Value;
    }

    private static async Task<long> GlobalEntrySumAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
        return await db.Entries.Select(e => e.Amount.Amount).SumAsync();
    }
}

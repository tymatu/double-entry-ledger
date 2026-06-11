using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ledger.Integration.Tests;

public sealed class LedgerPersistenceTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static Currency Czk => Currency.Create("CZK").Value;

    // Fresh database state before each test. TRUNCATE bypasses the append-only row trigger.
    public async Task InitializeAsync()
    {
        await using var db = fixture.CreateContext();
        await db.Database.ExecuteSqlRawAsync("TRUNCATE accounts, transactions, entries CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<Account> SeedAccountAsync(AccountType type, string name)
    {
        var account = Account.Create(Czk, name, Now, type).Value;
        await using var db = fixture.CreateContext();
        await db.Accounts.AddAsync(account);
        await db.SaveChangesAsync();
        return account;
    }

    private async Task<Transaction> SeedPostedTransferAsync(Account source, Account destination, long minor)
    {
        var tx = Transaction.RequestTransfer("idem-" + Guid.NewGuid(), "hash", source, destination, Money.FromMinor(minor, Czk), Now).Value;
        tx.Post(Now);
        await using var db = fixture.CreateContext();
        await db.Transactions.AddAsync(tx);
        await db.SaveChangesAsync();
        return tx;
    }

    [Fact]
    public async Task Posted_transfer_moves_the_balance_both_ways()
    {
        var treasury = await SeedAccountAsync(AccountType.Treasury, "treasury");
        var alice = await SeedAccountAsync(AccountType.User, "alice");

        await SeedPostedTransferAsync(treasury, alice, 1000);

        await using var db = fixture.CreateContext();
        var repo = new LedgerRepository(db);
        (await repo.GetPostedBalanceMinorAsync(alice.Id)).Should().Be(1000);
        (await repo.GetPostedBalanceMinorAsync(treasury.Id)).Should().Be(-1000);
    }

    [Fact]
    public async Task Pending_transaction_does_not_affect_balance()
    {
        var treasury = await SeedAccountAsync(AccountType.Treasury, "treasury");
        var alice = await SeedAccountAsync(AccountType.User, "alice");

        // Requested but not posted -> no entries -> no balance impact.
        var tx = Transaction.RequestTransfer("idem-pending", "hash", treasury, alice, Money.FromMinor(1000, Czk), Now).Value;
        await using (var db = fixture.CreateContext())
        {
            await db.Transactions.AddAsync(tx);
            await db.SaveChangesAsync();
        }

        await using var read = fixture.CreateContext();
        var repo = new LedgerRepository(read);
        (await repo.GetPostedBalanceMinorAsync(alice.Id)).Should().Be(0);
    }

    [Fact]
    public async Task Entries_are_append_only()
    {
        var treasury = await SeedAccountAsync(AccountType.Treasury, "treasury");
        var alice = await SeedAccountAsync(AccountType.User, "alice");
        await SeedPostedTransferAsync(treasury, alice, 1000);

        await using var db = fixture.CreateContext();
        var act = async () => await db.Database.ExecuteSqlRawAsync("UPDATE entries SET created_at = now();");

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task Only_one_treasury_per_currency_is_allowed()
    {
        await SeedAccountAsync(AccountType.Treasury, "treasury-1");

        var act = async () => await SeedAccountAsync(AccountType.Treasury, "treasury-2");

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task An_extra_entry_breaking_the_zero_sum_is_rejected_at_commit()
    {
        var treasury = await SeedAccountAsync(AccountType.Treasury, "treasury");
        var alice = await SeedAccountAsync(AccountType.User, "alice");
        var tx = await SeedPostedTransferAsync(treasury, alice, 1000); // two balanced entries on a Posted transaction

        await using var db = fixture.CreateContext();
        // Posted and currency-correct, but a lone +500 entry breaks the per-transaction sum = 0 invariant.
        var act = async () => await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO entries (id, transaction_id, account_id, amount, currency, created_at)
            VALUES ({Guid.NewGuid()}, {tx.Id.Value}, {alice.Id.Value}, {500L}, {"CZK"}, {Now})");

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task A_posted_transaction_status_cannot_be_changed()
    {
        var treasury = await SeedAccountAsync(AccountType.Treasury, "treasury");
        var alice = await SeedAccountAsync(AccountType.User, "alice");
        var tx = await SeedPostedTransferAsync(treasury, alice, 1000);

        await using var db = fixture.CreateContext();
        // Reviving a terminal transaction by hand must be rejected at the database, not just by the app.
        var act = async () => await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE transactions SET status = 0 WHERE id = {tx.Id.Value}");

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task A_posted_transaction_amount_cannot_be_changed()
    {
        var treasury = await SeedAccountAsync(AccountType.Treasury, "treasury");
        var alice = await SeedAccountAsync(AccountType.User, "alice");
        var tx = await SeedPostedTransferAsync(treasury, alice, 1000);

        await using var db = fixture.CreateContext();
        // A posted transaction's financial fields are frozen — its entries already reflect the agreed amount.
        var act = async () => await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE transactions SET amount = 9999 WHERE id = {tx.Id.Value}");

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task An_entry_currency_must_match_its_account()
    {
        var alice = await SeedAccountAsync(AccountType.User, "alice"); // CZK
        var tx = await SeedPendingTransactionAsync(alice);

        await using var db = fixture.CreateContext();
        var act = async () => await db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO entries (id, transaction_id, account_id, amount, currency, created_at)
            VALUES ({Guid.NewGuid()}, {tx.Id.Value}, {alice.Id.Value}, {500L}, {"EUR"}, {Now})");

        await act.Should().ThrowAsync<PostgresException>();
    }

    private async Task<Transaction> SeedPendingTransactionAsync(Account account)
    {
        var other = await SeedAccountAsync(AccountType.Treasury, "treasury");
        var tx = Transaction.RequestTransfer("idem-" + Guid.NewGuid(), "hash", other, account, Money.FromMinor(500, Czk), Now).Value;
        await using var db = fixture.CreateContext();
        await db.Transactions.AddAsync(tx);
        await db.SaveChangesAsync();
        return tx;
    }
}

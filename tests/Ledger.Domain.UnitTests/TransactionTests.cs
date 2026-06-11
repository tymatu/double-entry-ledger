namespace Ledger.Domain.UnitTests;

public class TransactionTests
{
    private static Result<Transaction> RequestTransfer(
        Account source,
        Account destination,
        Money amount,
        string idempotencyKey = "idem-1",
        string requestHash = "hash-1") =>
        Transaction.RequestTransfer(idempotencyKey, requestHash, source, destination, amount, Fixtures.Now);

    [Fact]
    public void RequestTransfer_creates_a_pending_transaction_without_entries()
    {
        var source = Fixtures.User(Fixtures.Czk, "alice");
        var destination = Fixtures.User(Fixtures.Czk, "bob");

        var result = RequestTransfer(source, destination, Fixtures.CzkMoney(500));

        result.IsSuccess.Should().BeTrue();
        var tx = result.Value;
        tx.Status.Should().Be(TransactionStatus.Pending);
        tx.Entries.Should().BeEmpty();                       // intent only — no balance impact yet
        tx.SourceAccountId.Should().Be(source.Id);
        tx.DestinationAccountId.Should().Be(destination.Id);
        tx.Amount.Should().Be(Fixtures.CzkMoney(500));
        tx.PostedAt.Should().BeNull();
    }

    [Fact]
    public void RequestTransfer_rejects_non_positive_amount()
    {
        var result = RequestTransfer(Fixtures.User(Fixtures.Czk), Fixtures.User(Fixtures.Czk), Fixtures.CzkMoney(0));

        result.Error.Should().Be(DomainErrors.Transfer.NonPositiveAmount);
    }

    [Fact]
    public void RequestTransfer_rejects_same_account()
    {
        var account = Fixtures.User(Fixtures.Czk);

        var result = RequestTransfer(account, account, Fixtures.CzkMoney(100));

        result.Error.Should().Be(DomainErrors.Transfer.SameAccount);
    }

    [Fact]
    public void RequestTransfer_rejects_currency_mismatch_between_accounts()
    {
        var result = RequestTransfer(Fixtures.User(Fixtures.Czk), Fixtures.User(Fixtures.Eur), Fixtures.CzkMoney(100));

        result.Error.Should().Be(DomainErrors.Transfer.CurrencyMismatch);
    }

    [Fact]
    public void RequestTransfer_rejects_amount_in_a_different_currency()
    {
        var amountInEur = Money.FromMinor(100, Fixtures.Eur);

        var result = RequestTransfer(Fixtures.User(Fixtures.Czk), Fixtures.User(Fixtures.Czk), amountInEur);

        result.Error.Should().Be(DomainErrors.Transfer.CurrencyMismatch);
    }

    [Fact]
    public void Post_materialises_two_balanced_entries_and_marks_posted()
    {
        var source = Fixtures.User(Fixtures.Czk, "alice");
        var destination = Fixtures.User(Fixtures.Czk, "bob");
        var tx = RequestTransfer(source, destination, Fixtures.CzkMoney(500)).Value;

        var result = tx.Post(Fixtures.Now);

        result.IsSuccess.Should().BeTrue();
        tx.Status.Should().Be(TransactionStatus.Posted);
        tx.PostedAt.Should().Be(Fixtures.Now);
        tx.Entries.Should().HaveCount(2);
        tx.Entries.Sum(e => e.Amount.Amount).Should().Be(0);               // double-entry invariant

        tx.Entries.Single(e => e.AccountId == source.Id).Amount.Should().Be(Fixtures.CzkMoney(-500));
        tx.Entries.Single(e => e.AccountId == destination.Id).Amount.Should().Be(Fixtures.CzkMoney(500));
    }

    [Fact]
    public void Post_gives_each_entry_its_own_money_instance()
    {
        var source = Fixtures.User(Fixtures.Czk, "alice");
        var destination = Fixtures.User(Fixtures.Czk, "bob");
        var tx = RequestTransfer(source, destination, Fixtures.CzkMoney(500)).Value;

        tx.Post(Fixtures.Now);

        // No Money instance is shared between the aggregate and its entries (EF Core tracks distinct owned objects).
        var debit = tx.Entries.Single(e => e.AccountId == source.Id).Amount;
        var credit = tx.Entries.Single(e => e.AccountId == destination.Id).Amount;
        ReferenceEquals(credit, tx.Amount).Should().BeFalse();
        ReferenceEquals(debit, tx.Amount).Should().BeFalse();
        ReferenceEquals(debit, credit).Should().BeFalse();
    }

    [Fact]
    public void Post_twice_is_rejected()
    {
        var tx = RequestTransfer(Fixtures.User(Fixtures.Czk), Fixtures.User(Fixtures.Czk, "bob"), Fixtures.CzkMoney(100)).Value;
        tx.Post(Fixtures.Now);

        var second = tx.Post(Fixtures.Now);

        second.Error.Should().Be(DomainErrors.Transaction.NotPending);
        tx.Entries.Should().HaveCount(2);                                  // no extra entries
    }

    [Fact]
    public void Fail_marks_failed_with_reason_and_no_entries()
    {
        var tx = RequestTransfer(Fixtures.User(Fixtures.Czk), Fixtures.User(Fixtures.Czk, "bob"), Fixtures.CzkMoney(100)).Value;

        var result = tx.Fail(DomainErrors.Transfer.InsufficientFunds.Message);

        result.IsSuccess.Should().BeTrue();
        tx.Status.Should().Be(TransactionStatus.Failed);
        tx.FailureReason.Should().Be(DomainErrors.Transfer.InsufficientFunds.Message);
        tx.Entries.Should().BeEmpty();
    }

    [Fact]
    public void Post_after_fail_is_rejected()
    {
        var tx = RequestTransfer(Fixtures.User(Fixtures.Czk), Fixtures.User(Fixtures.Czk, "bob"), Fixtures.CzkMoney(100)).Value;
        tx.Fail("nope");

        tx.Post(Fixtures.Now).Error.Should().Be(DomainErrors.Transaction.NotPending);
    }
}

namespace Ledger.Domain.UnitTests;

public class AccountTests
{
    [Fact]
    public void User_account_does_not_allow_negative_balance()
    {
        var account = Fixtures.User(Fixtures.Czk);

        account.Type.Should().Be(AccountType.User);
        account.AllowsNegativeBalance.Should().BeFalse();
    }

    [Fact]
    public void Treasury_account_allows_negative_balance()
    {
        Fixtures.Treasury(Fixtures.Czk).AllowsNegativeBalance.Should().BeTrue();
    }

    [Fact]
    public void Create_trims_the_name()
    {
        Account.Create(Fixtures.Czk, "  Alice  ", Fixtures.Now).Value.Name.Should().Be("Alice");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_rejects_empty_name(string? name)
    {
        var result = Account.Create(Fixtures.Czk, name!, Fixtures.Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(DomainErrors.Account.NameRequired);
    }

    [Fact]
    public void Create_rejects_too_long_name()
    {
        var result = Account.Create(Fixtures.Czk, new string('a', Account.MaxNameLength + 1), Fixtures.Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(DomainErrors.Account.NameTooLong);
    }
}

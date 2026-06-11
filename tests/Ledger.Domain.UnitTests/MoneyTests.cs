namespace Ledger.Domain.UnitTests;

public class MoneyTests
{
    [Fact]
    public void FromMinor_sets_amount_and_currency()
    {
        var money = Money.FromMinor(1_50, Fixtures.Czk);

        money.Amount.Should().Be(150);
        money.Currency.Should().Be(Fixtures.Czk);
    }

    [Fact]
    public void Zero_has_zero_amount()
    {
        Money.Zero(Fixtures.Czk).IsZero.Should().BeTrue();
    }

    [Fact]
    public void Addition_of_same_currency_sums_amounts()
    {
        var sum = Fixtures.CzkMoney(100) + Fixtures.CzkMoney(250);

        sum.Amount.Should().Be(350);
        sum.Currency.Should().Be(Fixtures.Czk);
    }

    [Fact]
    public void Subtraction_of_same_currency_subtracts_amounts()
    {
        (Fixtures.CzkMoney(100) - Fixtures.CzkMoney(250)).Amount.Should().Be(-150);
    }

    [Fact]
    public void Negate_flips_the_sign()
    {
        Fixtures.CzkMoney(100).Negate().Amount.Should().Be(-100);
        (-Fixtures.CzkMoney(100)).Amount.Should().Be(-100);
    }

    [Fact]
    public void Mixing_currencies_in_arithmetic_throws()
    {
        var czk = Fixtures.CzkMoney(100);
        var eur = Money.FromMinor(100, Fixtures.Eur);

        var act = () => _ = czk + eur;

        act.Should().Throw<CurrencyMismatchException>();
    }

    [Fact]
    public void Addition_overflow_throws_instead_of_wrapping()
    {
        var act = () => _ = Money.FromMinor(long.MaxValue, Fixtures.Czk) + Fixtures.CzkMoney(1);

        act.Should().Throw<OverflowException>();
    }

    [Fact]
    public void Subtraction_overflow_throws_instead_of_wrapping()
    {
        var act = () => _ = Money.FromMinor(long.MinValue, Fixtures.Czk) - Fixtures.CzkMoney(1);

        act.Should().Throw<OverflowException>();
    }

    [Fact]
    public void Negating_long_min_value_throws_instead_of_wrapping()
    {
        var act = () => _ = Money.FromMinor(long.MinValue, Fixtures.Czk).Negate();

        act.Should().Throw<OverflowException>();
    }

    [Fact]
    public void Equality_is_by_value()
    {
        Fixtures.CzkMoney(100).Should().Be(Fixtures.CzkMoney(100));
        Fixtures.CzkMoney(100).Should().NotBe(Fixtures.CzkMoney(101));
    }

    [Theory]
    [InlineData(5, true, false, false)]
    [InlineData(-5, false, true, false)]
    [InlineData(0, false, false, true)]
    public void Sign_predicates_reflect_amount(long minor, bool positive, bool negative, bool zero)
    {
        var money = Fixtures.CzkMoney(minor);

        money.IsPositive.Should().Be(positive);
        money.IsNegative.Should().Be(negative);
        money.IsZero.Should().Be(zero);
    }
}

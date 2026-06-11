namespace Ledger.Domain.UnitTests;

public class CurrencyTests
{
    [Theory]
    [InlineData("czk", "CZK")]
    [InlineData("Eur", "EUR")]
    [InlineData("  usd  ", "USD")]
    public void Create_normalises_to_uppercase_and_trims(string input, string expected)
    {
        var result = Currency.Create(input);

        result.IsSuccess.Should().BeTrue();
        result.Value.Code.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_rejects_empty(string? input)
    {
        var result = Currency.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(DomainErrors.Currency.Empty);
    }

    [Theory]
    [InlineData("CZ")]
    [InlineData("CZKK")]
    [InlineData("C1K")]
    public void Create_rejects_non_three_letter_codes(string input)
    {
        var result = Currency.Create(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(DomainErrors.Currency.Invalid);
    }

    [Fact]
    public void Equality_is_by_code()
    {
        Currency.Create("CZK").Value.Should().Be(Currency.Create("czk").Value);
    }
}

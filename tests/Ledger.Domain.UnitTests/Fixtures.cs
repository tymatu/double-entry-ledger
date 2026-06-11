namespace Ledger.Domain.UnitTests;

/// <summary>Shared, deterministic building blocks for the domain tests.</summary>
internal static class Fixtures
{
    public static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static Currency Czk => Currency.Create("CZK").Value;
    public static Currency Eur => Currency.Create("EUR").Value;

    public static Account User(Currency currency, string name = "user") =>
        Account.Create(currency, name, Now).Value;

    public static Account Treasury(Currency currency) =>
        Account.Create(currency, "treasury", Now, AccountType.Treasury).Value;

    public static Money CzkMoney(long minor) => Money.FromMinor(minor, Currency.Create("CZK").Value);
}

namespace Ledger.Domain;

/// <summary>
/// A monetary amount in minor units (haléř / cent) plus its currency. Integer minor units avoid floating-point
/// rounding entirely. Immutable value object; cross-currency arithmetic is forbidden.
/// </summary>
public sealed record Money
{
    /// <summary>Signed amount in minor units. Negative = debit, positive = credit.</summary>
    public long Amount { get; }

    public Currency Currency { get; }

    private Money(long amount, Currency currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public static Money FromMinor(long amount, Currency currency) => new(amount, currency);
    public static Money Zero(Currency currency) => new(0, currency);

    public bool IsPositive => Amount > 0;
    public bool IsNegative => Amount < 0;
    public bool IsZero => Amount == 0;

    // Checked: overflow throws rather than silently wrapping a balance.
    public Money Negate() => new(checked(-Amount), Currency);

    public static Money operator +(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return new Money(checked(left.Amount + right.Amount), left.Currency);
    }

    public static Money operator -(Money left, Money right)
    {
        EnsureSameCurrency(left, right);
        return new Money(checked(left.Amount - right.Amount), left.Currency);
    }

    public static Money operator -(Money value) => value.Negate();

    private static void EnsureSameCurrency(Money left, Money right)
    {
        if (left.Currency != right.Currency)
            throw new CurrencyMismatchException(left.Currency, right.Currency);
    }

    public override string ToString() => $"{Amount} {Currency}";
}

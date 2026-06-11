namespace Ledger.Domain;

/// <summary>An ISO 4217 currency, normalised to a 3-letter uppercase code (e.g. <c>CZK</c>). Value object; construction is validated.</summary>
public sealed record Currency
{
    public string Code { get; }

    private Currency(string code) => Code = code;

    public static Result<Currency> Create(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Result.Failure<Currency>(DomainErrors.Currency.Empty);

        var normalised = code.Trim().ToUpperInvariant();
        if (normalised.Length != 3 || !normalised.All(char.IsAsciiLetter))
            return Result.Failure<Currency>(DomainErrors.Currency.Invalid);

        return Result.Success(new Currency(normalised));
    }

    public override string ToString() => Code;
}

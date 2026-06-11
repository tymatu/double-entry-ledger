namespace Ledger.Domain;

/// <summary>Thrown when arithmetic mixes two currencies — a bug, not an expected outcome, hence an exception not a Result.</summary>
public sealed class CurrencyMismatchException(Currency left, Currency right)
    : Exception($"Cannot operate on Money of different currencies: {left} and {right}.");

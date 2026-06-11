namespace Ledger.Domain.Common;

/// <summary>Catalogue of expected domain errors. Codes are stable and map to API responses (e.g. <c>IdempotencyConflict</c> -> 409).</summary>
public static class DomainErrors
{
    public static class Currency
    {
        public static readonly Error Empty = new("Currency.Empty", "Currency code must be provided.");
        public static readonly Error Invalid = new("Currency.Invalid", "Currency must be a 3-letter ISO 4217 code.");
    }

    public static class Account
    {
        public static readonly Error NameRequired = new("Account.NameRequired", "Account name must be provided.");
        public static readonly Error NameTooLong = new("Account.NameTooLong", "Account name must be at most 100 characters.");
        public static readonly Error NotFound = new("Account.NotFound", "Account was not found.");
    }

    public static class Transfer
    {
        public static readonly Error IdempotencyKeyRequired = new("Transfer.IdempotencyKeyRequired", "Idempotency key must be provided.");
        public static readonly Error RequestHashRequired = new("Transfer.RequestHashRequired", "Request hash must be provided.");
        public static readonly Error NonPositiveAmount = new("Transfer.NonPositiveAmount", "Transfer amount must be positive.");
        public static readonly Error SameAccount = new("Transfer.SameAccount", "Source and destination accounts must differ.");
        public static readonly Error CurrencyMismatch = new("Transfer.CurrencyMismatch", "All accounts and the amount must share one currency.");
        public static readonly Error TreasuryNotAllowed = new("Transfer.TreasuryNotAllowed", "A Treasury account cannot take part in a regular transfer; use funding instead.");
        public static readonly Error InsufficientFunds = new("Transfer.InsufficientFunds", "Source account has insufficient funds.");
        public static readonly Error IdempotencyConflict = new("Transfer.IdempotencyConflict", "The idempotency key was already used with a different request.");
    }

    public static class Transaction
    {
        public static readonly Error NotPending = new("Transaction.NotPending", "Only a pending transaction can change its state.");
        public static readonly Error NotFound = new("Transaction.NotFound", "Transaction was not found.");
    }
}

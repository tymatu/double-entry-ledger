namespace Ledger.Api;

// Request/response DTOs for the HTTP layer. They are deliberately separate from the
// domain/application types so the wire shape can evolve independently.

public sealed record CreateAccountRequest(string Currency, string Name);

public sealed record TransferRequest(
    Guid SourceAccountId,
    Guid DestinationAccountId,
    long AmountMinor,
    string Currency);

public sealed record FundRequest(
    Guid DestinationAccountId,
    long AmountMinor,
    string Currency);

public sealed record MovementResponse(Guid TransactionId, string Status, bool Replayed);

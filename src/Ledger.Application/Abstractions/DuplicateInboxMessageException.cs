namespace Ledger.Application.Abstractions;

/// <summary>
/// An inbox <c>message_id</c> was recorded twice (PK already exists) — a duplicate delivery whose work is done.
/// The posting use case catches it, rolls back, and treats the message as processed.
/// </summary>
public sealed class DuplicateInboxMessageException(Exception inner)
    : Exception("This message has already been processed (duplicate delivery).", inner);

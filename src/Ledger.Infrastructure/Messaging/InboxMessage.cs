namespace Ledger.Infrastructure.Messaging;

/// <summary>
/// Record of an already-processed inbound message. <see cref="MessageId"/> equals the originating
/// <see cref="OutboxMessage.Id"/>, so inserting it inside the posting transaction makes consumption idempotent —
/// a duplicate delivery hits the primary key and rolls back the repeated work.
/// </summary>
internal sealed class InboxMessage
{
    public Guid MessageId { get; private set; }
    public DateTimeOffset ProcessedAt { get; private set; }

    private InboxMessage() { }

    public static InboxMessage Create(Guid messageId, DateTimeOffset processedAt) => new()
    {
        MessageId = messageId,
        ProcessedAt = processedAt,
    };
}

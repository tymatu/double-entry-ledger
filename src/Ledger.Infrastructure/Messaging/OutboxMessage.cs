namespace Ledger.Infrastructure.Messaging;

/// <summary>
/// A domain event awaiting publication to RabbitMQ. Written in the same transaction as the business change
/// it describes (no dual-write); its <see cref="Id"/> is reused as the consumer's <c>message_id</c> for dedup.
/// </summary>
internal sealed class OutboxMessage
{
    public Guid Id { get; private set; }
    public string Type { get; private set; } = null!;
    public string Payload { get; private set; } = null!;
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Null while unpublished; set once the broker confirms the publish.</summary>
    public DateTimeOffset? ProcessedAt { get; private set; }

    public int AttemptCount { get; private set; }

    /// <summary>Backoff gate: not eligible for publishing until this time.</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>Dispatcher lease — guards against a crashed worker holding rows forever.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>Token of the lease holder; finalizing checks it so it can't finalize a re-claimed row.</summary>
    public Guid? LockedBy { get; private set; }

    public string? LastError { get; private set; }

    private OutboxMessage() { }

    public static OutboxMessage Create(string type, string payload, DateTimeOffset occurredAt) => new()
    {
        Id = Guid.NewGuid(),
        Type = type,
        Payload = payload,
        OccurredAt = occurredAt,
        ProcessedAt = null,
        AttemptCount = 0,
        NextAttemptAt = occurredAt,
        LockedUntil = null,
        LastError = null,
    };
}

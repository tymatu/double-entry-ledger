namespace Ledger.Infrastructure.Messaging;

/// <summary>Publishes a message to the broker and waits for the broker's confirm (at-least-once publication).</summary>
public interface IMessagePublisher
{
    /// <summary>
    /// Publishes <paramref name="body"/>; <paramref name="messageId"/> is reused by the consumer's inbox. Throws
    /// if the broker nacks or the message is unroutable, so the dispatcher leaves the outbox row to retry.
    /// </summary>
    Task PublishAsync(string routingKey, string messageId, string type, ReadOnlyMemory<byte> body, CancellationToken ct = default);
}

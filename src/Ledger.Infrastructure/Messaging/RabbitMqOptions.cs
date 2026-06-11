namespace Ledger.Infrastructure.Messaging;

/// <summary>Connection and topology settings for the RabbitMQ money path. Bound from the <c>RabbitMq</c> config section.</summary>
public sealed class RabbitMqOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string Username { get; set; } = "ledger";
    public string Password { get; set; } = "ledger";

    /// <summary>Direct exchange carrying <c>transfer.requested</c> events.</summary>
    public string Exchange { get; set; } = "ledger.exchange";
    public string Queue { get; set; } = "transfers.queue";
    public string RoutingKey { get; set; } = "transfer.requested";

    /// <summary>Dead-letter exchange/queue for messages that exhaust their delivery limit.</summary>
    public string DeadLetterExchange { get; set; } = "ledger.dlx";
    public string DeadLetterQueue { get; set; } = "transfers.dlq";

    /// <summary>Quorum-queue delivery limit: after this many failed deliveries a message is dead-lettered.</summary>
    public int DeliveryLimit { get; set; } = 5;

    /// <summary>How many unacked messages the consumer may hold at once.</summary>
    public ushort PrefetchCount { get; set; } = 10;
}

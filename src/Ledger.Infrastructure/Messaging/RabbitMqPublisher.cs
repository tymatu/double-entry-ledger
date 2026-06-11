using RabbitMQ.Client;

namespace Ledger.Infrastructure.Messaging;

/// <summary>
/// Publishes to the ledger exchange on a confirm-tracking channel: the publish completes only after the broker
/// confirms, and <c>mandatory</c> surfaces an unroutable message as a failure. Serialised — a channel isn't thread-safe.
/// </summary>
public sealed class RabbitMqPublisher(RabbitMqConnection connection, RabbitMqOptions options)
    : IMessagePublisher, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IChannel? _channel;

    public async Task PublishAsync(
        string routingKey, string messageId, string type, ReadOnlyMemory<byte> body, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var channel = await EnsureChannelAsync(ct);
            var properties = new BasicProperties
            {
                Persistent = true,
                MessageId = messageId,
                Type = type,
                ContentType = "application/json",
            };

            await channel.BasicPublishAsync(
                exchange: options.Exchange,
                routingKey: routingKey,
                mandatory: true,
                basicProperties: properties,
                body: body,
                cancellationToken: ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken ct)
    {
        if (_channel is { IsOpen: true })
            return _channel;

        var conn = await connection.GetAsync(ct);
        _channel = await conn.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            ct);
        return _channel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null)
            await _channel.DisposeAsync();
        _gate.Dispose();
    }
}

using System.Text;
using System.Text.Json;
using Ledger.Application.Transfers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Ledger.Infrastructure.Messaging;

/// <summary>
/// Consumes <c>transfer.requested</c> messages and posts each transaction via <see cref="PostTransferService"/>.
/// Acks on success, nacks (requeue) on failure — the quorum queue dead-letters a poison message once its delivery
/// limit is hit. The inbox absorbs duplicate deliveries, so redelivery (including after the reconnect loop fires)
/// is always safe.
/// </summary>
public sealed class TransferConsumer(
    IServiceScopeFactory scopeFactory,
    RabbitMqConnection connection,
    RabbitMqOptions options,
    ILogger<TransferConsumer> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeUntilClosedAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "TransferConsumer connection lost; reconnecting in {Delay}.", ReconnectDelay);
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try { await Task.Delay(ReconnectDelay, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task ConsumeUntilClosedAsync(CancellationToken stoppingToken)
    {
        var conn = await connection.GetAsync(stoppingToken);
        await using var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: options.PrefetchCount, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (sender, ea) => OnReceivedAsync(sender, ea, stoppingToken);
        await channel.BasicConsumeAsync(options.Queue, autoAck: false, consumer, stoppingToken);

        logger.LogInformation("TransferConsumer subscribed to {Queue}.", options.Queue);

        // Idle until the channel/connection drops or we stop, then the outer loop reconnects.
        while (!stoppingToken.IsCancellationRequested && channel.IsOpen && conn.IsOpen)
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
    }

    private async Task OnReceivedAsync(object sender, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        var channel = ((AsyncEventingBasicConsumer)sender).Channel;
        try
        {
            await HandleAsync(ea, ct);
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Processing message {MessageId} failed; nacking for retry/DLQ.", ea.BasicProperties.MessageId);
            try
            {
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, ct);
            }
            catch (Exception nackEx)
            {
                logger.LogWarning(nackEx, "Nack failed (channel closing); the message will be redelivered.");
            }
        }
    }

    /// <summary>Posts the transaction the message refers to. Throws on anything that should be retried or dead-lettered.</summary>
    public async Task<PostTransferResult> HandleAsync(BasicDeliverEventArgs ea, CancellationToken ct)
    {
        var rawMessageId = ea.BasicProperties.MessageId;
        if (!Guid.TryParse(rawMessageId, out var messageId))
            throw new InvalidOperationException($"Message has a missing or invalid MessageId: '{rawMessageId}'.");

        var json = Encoding.UTF8.GetString(ea.Body.Span);
        var evt = JsonSerializer.Deserialize<TransferRequested>(json, JsonOptions)
            ?? throw new InvalidOperationException("Message body is not a TransferRequested payload.");

        using var scope = scopeFactory.CreateScope();
        var poster = scope.ServiceProvider.GetRequiredService<PostTransferService>();
        var result = await poster.ExecuteAsync(evt.TransactionId, messageId, ct);

        logger.LogInformation("Message {MessageId} for transaction {TransactionId} -> {Result}.",
            messageId, evt.TransactionId, result);
        return result;
    }
}

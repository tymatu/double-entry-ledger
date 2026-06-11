using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Ledger.Infrastructure.Messaging;

/// <summary>
/// Idempotently declares the exchange, the durable quorum work queue (delivery limit + DLX), and the dead-letter
/// queue on startup. Retries while the broker comes up so <c>docker compose up</c> ordering is tolerated.
/// </summary>
public sealed class RabbitMqTopologyInitializer(
    RabbitMqConnection connection, RabbitMqOptions options, ILogger<RabbitMqTopologyInitializer> logger)
    : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        const int maxAttempts = 10;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DeclareAsync(cancellationToken);
                logger.LogInformation("RabbitMQ topology declared (exchange {Exchange}, queue {Queue}).",
                    options.Exchange, options.Queue);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
            {
                var delay = TimeSpan.FromSeconds(Math.Min(5, attempt));
                logger.LogWarning(ex, "RabbitMQ topology declaration failed (attempt {Attempt}/{Max}); retrying in {Delay}.",
                    attempt, maxAttempts, delay);
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    private async Task DeclareAsync(CancellationToken ct)
    {
        var conn = await connection.GetAsync(ct);
        await using var channel = await conn.CreateChannelAsync(cancellationToken: ct);

        await channel.ExchangeDeclareAsync(options.Exchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(options.DeadLetterExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: ct);

        // Dead-letter queue: dead-lettered messages keep their routing key, so bind it the same way.
        await channel.QueueDeclareAsync(options.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(options.DeadLetterQueue, options.DeadLetterExchange, options.RoutingKey, cancellationToken: ct);

        // Work queue: quorum, so the broker counts deliveries and dead-letters after the limit.
        var args = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = options.DeadLetterExchange,
            ["x-delivery-limit"] = options.DeliveryLimit,
        };
        await channel.QueueDeclareAsync(options.Queue, durable: true, exclusive: false, autoDelete: false, arguments: args, cancellationToken: ct);
        await channel.QueueBindAsync(options.Queue, options.Exchange, options.RoutingKey, cancellationToken: ct);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

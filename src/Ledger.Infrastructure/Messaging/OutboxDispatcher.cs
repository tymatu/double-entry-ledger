using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ledger.Infrastructure.Messaging;

/// <summary>
/// Publishes outbox messages to RabbitMQ. Each cycle claims a leased batch, publishes with publisher confirms
/// outside the claim (no DB transaction held across the network call), then marks rows processed or schedules a
/// backoff retry. A crash between claim and finalize is self-healing — the lease expires and rows are re-claimed.
/// </summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IMessagePublisher publisher,
    RabbitMqOptions options,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);
    private const int BatchSize = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var published = await DispatchOnceAsync(stoppingToken);
                if (published == 0)
                    await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox dispatch cycle failed.");
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    /// <summary>Runs one claim → publish → finalize cycle and returns how many messages were published.</summary>
    public async Task<int> DispatchOnceAsync(CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<OutboxStore>();

        // Identifies this claim, so finalizing only touches rows we still own (lease not expired/stolen).
        var lockToken = Guid.NewGuid();
        var batch = await store.ClaimBatchAsync(lockToken, BatchSize, Lease, ct);
        if (batch.Count == 0)
            return 0;

        var published = 0;
        foreach (var message in batch)
        {
            try
            {
                await publisher.PublishAsync(
                    options.RoutingKey, message.Id.ToString(), message.Type, Encoding.UTF8.GetBytes(message.Payload), ct);
                await store.MarkProcessedAsync(message.Id, lockToken, ct);
                published++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Publishing outbox message {MessageId} failed; will retry with backoff.", message.Id);
                await store.MarkFailedAsync(message.Id, lockToken, Truncate(ex.Message, 500), ct);
            }
        }

        return published;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

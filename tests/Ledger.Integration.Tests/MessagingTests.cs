using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ledger.Application;
using Ledger.Application.Accounts;
using Ledger.Application.Transfers;
using Ledger.Domain.Transactions;
using Ledger.Infrastructure;
using Ledger.Infrastructure.Messaging;
using Ledger.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace Ledger.Integration.Tests;

/// <summary>
/// End-to-end tests of the async money path against a real PostgreSQL and RabbitMQ: the outbox dispatcher
/// (publish-once under parallel workers), the full request → publish → consume → post round trip, and the
/// dead-letter path for a message that never succeeds.
/// </summary>
public sealed class MessagingTests(MessagingFixture fixture)
    : IClassFixture<MessagingFixture>, IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await using var db = fixture.CreateContext();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE accounts, transactions, entries, outbox_messages, inbox_messages CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Parallel_dispatchers_publish_each_outbox_message_exactly_once()
    {
        var options = fixture.CreateOptions("dispatch");
        await using var provider = BuildProvider(options);
        await DeclareTopologyAsync(provider);

        await SeedTreasuryAsync(provider, "CZK");
        var source = await CreateAccountAsync(provider, "CZK", "source");
        var dest = await CreateAccountAsync(provider, "CZK", "dest");

        const int count = 20;
        for (var i = 0; i < count; i++)
            (await RequestTransferAsync(provider, source.Id, dest.Id, 1, "CZK", $"d-{i}")).IsSuccess.Should().BeTrue();

        // Two dispatchers race for the same outbox rows; FOR UPDATE SKIP LOCKED must keep them disjoint.
        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();
        var published = (await Task.WhenAll(dispatcher.DispatchOnceAsync(), dispatcher.DispatchOnceAsync())).Sum();
        published.Should().Be(count);

        var messageIds = await DrainQueueAsync(provider, options.Queue, count);
        messageIds.Should().HaveCount(count);
        messageIds.Distinct().Should().HaveCount(count); // no row published twice

        await using var db = fixture.CreateContext();
        var unpublished = await db.Database
            .SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM outbox_messages WHERE processed_at IS NULL")
            .SingleAsync();
        unpublished.Should().Be(0);
    }

    [Fact]
    public async Task A_requested_funding_is_posted_through_the_broker()
    {
        var options = fixture.CreateOptions("roundtrip");
        await using var provider = BuildProvider(options);
        await DeclareTopologyAsync(provider);
        await SeedTreasuryAsync(provider, "CZK");
        var user = await CreateAccountAsync(provider, "CZK", "user");

        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();
        var consumer = provider.GetRequiredService<TransferConsumer>();
        using var cts = new CancellationTokenSource();
        await dispatcher.StartAsync(cts.Token);
        await consumer.StartAsync(cts.Token);
        try
        {
            var fund = await FundAsync(provider, user.Id, 500, "fund-1");
            fund.IsSuccess.Should().BeTrue();
            fund.Value.Status.ToString().Should().Be("Pending"); // 202: not posted yet

            await WaitUntilAsync(async () => await BalanceAsync(provider, user.Id) == 500, TimeSpan.FromSeconds(20));
            (await BalanceAsync(provider, user.Id)).Should().Be(500);
        }
        finally
        {
            await dispatcher.StopAsync(cts.Token);
            await consumer.StopAsync(cts.Token);
        }
    }

    [Fact]
    public async Task A_message_that_never_processes_is_dead_lettered()
    {
        var options = fixture.CreateOptions("poison");
        await using var provider = BuildProvider(options);
        await DeclareTopologyAsync(provider);

        var consumer = provider.GetRequiredService<TransferConsumer>();
        using var cts = new CancellationTokenSource();
        await consumer.StartAsync(cts.Token);
        try
        {
            // Well-formed envelope referencing a transaction that does not exist: every delivery throws,
            // so after the delivery limit the quorum queue dead-letters it.
            await PublishPoisonAsync(provider, options);

            var dead = await WaitForMessageAsync(provider, options.DeadLetterQueue, TimeSpan.FromSeconds(30));
            dead.Should().BeTrue();
        }
        finally
        {
            await consumer.StopAsync(cts.Token);
        }
    }

    [Fact]
    public async Task The_activity_simulator_drives_load_through_the_pipeline_and_stays_balanced()
    {
        var options = fixture.CreateOptions("simulator");
        var simulator = new SimulatorOptions
        {
            Enabled = true,
            Currency = "CZK",
            AccountCount = 4,
            InitialFundingMinor = 10_000,
            TransferIntervalMs = 30,
            MinAmountMinor = 1,
            MaxAmountMinor = 200,
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(fixture.ConnectionString);
        services.AddMessaging(options);
        services.AddWorkers(new ReconciliationOptions(), simulator);
        await using var provider = services.BuildServiceProvider();
        await DeclareTopologyAsync(provider);

        var dispatcher = provider.GetRequiredService<OutboxDispatcher>();
        var consumer = provider.GetRequiredService<TransferConsumer>();
        var activity = provider.GetRequiredService<ActivitySimulator>();
        using var cts = new CancellationTokenSource();
        await dispatcher.StartAsync(cts.Token);
        await consumer.StartAsync(cts.Token);
        await activity.StartAsync(cts.Token);
        try
        {
            // The simulator funds every account (AccountCount postings) and then transfers between them.
            // Require strictly more than the fundings, i.e. at least one User -> User transfer actually posted.
            await WaitUntilAsync(async () => await PostedCountAsync() > simulator.AccountCount, TimeSpan.FromSeconds(40));
            (await PostedCountAsync()).Should().BeGreaterThan(simulator.AccountCount);
        }
        finally
        {
            await activity.StopAsync(cts.Token);
            await dispatcher.StopAsync(cts.Token);
            await consumer.StopAsync(cts.Token);
        }

        // Whatever the simulator did, the ledger stays balanced (pending work has no entries yet).
        using var scope = provider.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<Ledger.Application.Reconciliation.ReconcileHandler>().HandleAsync();
        report.IsBalanced.Should().BeTrue();
    }

    private async Task<int> PostedCountAsync()
    {
        await using var db = fixture.CreateContext();
        return await db.Transactions.CountAsync(t => t.Status == TransactionStatus.Posted);
    }

    // --- helpers ---------------------------------------------------------------

    private ServiceProvider BuildProvider(RabbitMqOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddInfrastructure(fixture.ConnectionString);
        services.AddMessaging(options);
        return services.BuildServiceProvider();
    }

    private static async Task DeclareTopologyAsync(IServiceProvider provider)
        => await provider.GetRequiredService<RabbitMqTopologyInitializer>().StartAsync(CancellationToken.None);

    private static async Task SeedTreasuryAsync(IServiceProvider provider, string currency)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<TreasurySeeder>().EnsureAsync([currency]);
    }

    private static async Task<AccountSummary> CreateAccountAsync(IServiceProvider provider, string currency, string name)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<CreateAccountHandler>()
            .HandleAsync(new CreateAccountCommand(currency, name));
        result.IsSuccess.Should().BeTrue();
        return result.Value;
    }

    private static async Task<Ledger.Domain.Common.Result<MovementOutcome>> RequestTransferAsync(
        IServiceProvider provider, Guid source, Guid dest, long amount, string currency, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<TransferHandler>()
            .HandleAsync(new TransferCommand(source, dest, amount, currency, key));
    }

    private static async Task<Ledger.Domain.Common.Result<MovementOutcome>> FundAsync(
        IServiceProvider provider, Guid destination, long amount, string key)
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FundAccountHandler>()
            .HandleAsync(new FundAccountCommand(destination, amount, "CZK", key));
    }

    private static async Task<long> BalanceAsync(IServiceProvider provider, Guid accountId)
    {
        using var scope = provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<GetAccountBalanceHandler>().HandleAsync(accountId);
        return result.Value.BalanceMinor;
    }

    private static async Task<IReadOnlyList<string>> DrainQueueAsync(IServiceProvider provider, string queue, int expected)
    {
        var connection = await provider.GetRequiredService<RabbitMqConnection>().GetAsync();
        await using var channel = await connection.CreateChannelAsync();

        var ids = new List<string>();
        var deadline = Stopwatch.StartNew();
        while (ids.Count < expected && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            var result = await channel.BasicGetAsync(queue, autoAck: true);
            if (result is null)
            {
                await Task.Delay(150);
                continue;
            }
            ids.Add(result.BasicProperties.MessageId ?? "");
        }
        return ids;
    }

    private static async Task PublishPoisonAsync(IServiceProvider provider, RabbitMqOptions options)
    {
        var connection = await provider.GetRequiredService<RabbitMqConnection>().GetAsync();
        await using var channel = await connection.CreateChannelAsync();

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new TransferRequested(Guid.NewGuid())));
        var properties = new BasicProperties { MessageId = Guid.NewGuid().ToString(), Persistent = true };
        await channel.BasicPublishAsync(options.Exchange, options.RoutingKey, mandatory: true, basicProperties: properties, body: body);
    }

    private static async Task<bool> WaitForMessageAsync(IServiceProvider provider, string queue, TimeSpan timeout)
    {
        var connection = await provider.GetRequiredService<RabbitMqConnection>().GetAsync();
        await using var channel = await connection.CreateChannelAsync();

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            var result = await channel.BasicGetAsync(queue, autoAck: true);
            if (result is not null)
                return true;
            await Task.Delay(250);
        }
        return false;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            if (await condition())
                return;
            await Task.Delay(200);
        }
    }
}

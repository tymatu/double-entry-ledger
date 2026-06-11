using Ledger.Application.Abstractions;
using Ledger.Application.Accounts;
using Ledger.Application.Transfers;
using Ledger.Domain;
using Ledger.Domain.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ledger.Infrastructure.Workers;

/// <summary>
/// Generates a self-sustaining stream of activity so the system has realistic data without real users. On start
/// it seeds Treasury, ensures N user accounts exist and funds them, then keeps requesting random transfers through
/// the normal async money path. Enabled by configuration only.
/// </summary>
public sealed class ActivitySimulator(
    IServiceScopeFactory scopeFactory,
    SimulatorOptions options,
    ILogger<ActivitySimulator> logger) : BackgroundService
{
    private readonly Random _random = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var accountIds = await SetupAsync(stoppingToken);
        if (accountIds.Count < 2)
        {
            logger.LogWarning("Activity simulator needs at least two accounts; not generating activity.");
            return;
        }

        logger.LogInformation("Activity simulator running over {Count} {Currency} accounts.", accountIds.Count, options.Currency);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var (from, to) = PickPair(accountIds);
                var amount = _random.NextInt64(options.MinAmountMinor, options.MaxAmountMinor + 1);

                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<TransferHandler>().HandleAsync(
                    new TransferCommand(from, to, amount, options.Currency, $"sim-{Guid.NewGuid():N}"), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Simulated transfer failed.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(options.TransferIntervalMs), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<IReadOnlyList<Guid>> SetupAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var services = scope.ServiceProvider;

        await services.GetRequiredService<TreasurySeeder>().EnsureAsync([options.Currency], ct);

        var currency = Currency.Create(options.Currency).Value;
        var accounts = (await services.GetRequiredService<ILedgerRepository>().GetUserAccountIdsAsync(currency, ct)).ToList();

        var createAccount = services.GetRequiredService<CreateAccountHandler>();
        for (var i = accounts.Count; i < options.AccountCount; i++)
        {
            var created = await createAccount.HandleAsync(new CreateAccountCommand(options.Currency, $"sim-user-{i + 1}"), ct);
            if (created.IsSuccess)
                accounts.Add(created.Value.Id);
        }

        // Fund every account once (idempotent by key) so there is money to move; funding posts asynchronously.
        var fund = services.GetRequiredService<FundAccountHandler>();
        var fundingIds = new List<TransactionId>();
        foreach (var id in accounts)
        {
            var result = await fund.HandleAsync(
                new FundAccountCommand(id, options.InitialFundingMinor, options.Currency, $"sim-fund-{id}"), ct);
            if (result.IsSuccess)
                fundingIds.Add(new TransactionId(result.Value.TransactionId));
        }

        // Wait for funding to post before transferring; otherwise early transfers fail for insufficient
        // funds while the money is still in flight through the queue.
        await WaitUntilPostedAsync(services.GetRequiredService<ILedgerRepository>(), fundingIds, ct);

        return accounts;
    }

    private async Task WaitUntilPostedAsync(ILedgerRepository repository, List<TransactionId> fundingIds, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (fundingIds.Count > 0 && DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var stillPending = new List<TransactionId>();
            foreach (var id in fundingIds)
            {
                var transaction = await repository.GetTransactionAsync(id, ct);
                if (transaction is null || transaction.Status != TransactionStatus.Posted)
                    stillPending.Add(id);
            }

            fundingIds = stillPending;
            if (fundingIds.Count > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
        }

        if (fundingIds.Count > 0)
            logger.LogWarning("Simulator proceeding with {Count} funding transactions not yet posted.", fundingIds.Count);
    }

    private (Guid From, Guid To) PickPair(IReadOnlyList<Guid> accounts)
    {
        var from = _random.Next(accounts.Count);
        int to;
        do { to = _random.Next(accounts.Count); } while (to == from);
        return (accounts[from], accounts[to]);
    }
}

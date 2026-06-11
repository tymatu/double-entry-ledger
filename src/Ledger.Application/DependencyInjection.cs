using Ledger.Application.Accounts;
using Ledger.Application.Reconciliation;
using Ledger.Application.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.Application;

public static class DependencyInjection
{
    /// <summary>Registers the application's use-case handlers. Infrastructure supplies their ports.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<CreateAccountHandler>();
        services.AddScoped<ListAccountsHandler>();
        services.AddScoped<GetAccountHandler>();
        services.AddScoped<GetAccountBalanceHandler>();
        services.AddScoped<GetAccountEntriesHandler>();
        services.AddScoped<TransferService>();
        services.AddScoped<TransferHandler>();
        services.AddScoped<FundAccountHandler>();
        services.AddScoped<PostTransferService>();
        services.AddScoped<GetTransferStatusHandler>();
        services.AddScoped<ReconcileHandler>();
        return services;
    }
}

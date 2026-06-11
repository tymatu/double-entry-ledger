using Ledger.Application.Abstractions;
using Ledger.Infrastructure.Messaging;
using Ledger.Infrastructure.Persistence;
using Ledger.Infrastructure.Workers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ledger.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<LedgerDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<ILedgerRepository, LedgerRepository>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<TreasurySeeder>();
        return services;
    }

    /// <summary>
    /// Registers the RabbitMQ money path (connection, publisher, dispatcher, consumer, topology). The concrete
    /// worker types are also resolvable so tests can drive a single cycle deterministically.
    /// </summary>
    public static IServiceCollection AddMessaging(this IServiceCollection services, RabbitMqOptions options)
    {
        services.AddSingleton(options);
        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<IMessagePublisher, RabbitMqPublisher>();
        services.AddScoped<OutboxStore>();

        services.AddSingleton<RabbitMqTopologyInitializer>();
        services.AddHostedService(sp => sp.GetRequiredService<RabbitMqTopologyInitializer>());

        services.AddSingleton<OutboxDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxDispatcher>());

        services.AddSingleton<TransferConsumer>();
        services.AddHostedService(sp => sp.GetRequiredService<TransferConsumer>());

        return services;
    }

    /// <summary>Registers the reconciliation job and (when enabled) the activity simulator, both resolvable for tests.</summary>
    public static IServiceCollection AddWorkers(
        this IServiceCollection services, ReconciliationOptions reconciliation, SimulatorOptions simulator)
    {
        services.AddSingleton(reconciliation);
        services.AddSingleton<ReconciliationJob>();
        services.AddHostedService(sp => sp.GetRequiredService<ReconciliationJob>());

        services.AddSingleton(simulator);
        if (simulator.Enabled)
        {
            services.AddSingleton<ActivitySimulator>();
            services.AddHostedService(sp => sp.GetRequiredService<ActivitySimulator>());
        }

        return services;
    }
}

using JasperFx;
using JasperFx.Events.Daemon;
using Marten;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AutoClutch.CQRS.Infrastructure;

public static class CqrsServiceCollectionExtensions
{
    private static readonly object DataSourceKey = new();

    /// <summary>Registers the default Marten store, the SQL write coordinator, and SignalR save outcomes.</summary>
    public static IServiceCollection AddAutoClutchCqrs(this IServiceCollection services, string connectionString,
        Action<StoreOptions> configure, DaemonMode daemonMode = DaemonMode.Solo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(configure);
        services.AddHttpContextAccessor();
        services.AddSignalR();
        services.AddKeyedSingleton<NpgsqlDataSource>(DataSourceKey, (_, _) =>
            NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { Enlist = false }.ConnectionString));
        services.AddSingleton<SaveOutcomePublisher>();
        services.AddScoped(provider => new PostgresSaveWriter(
            provider.GetRequiredKeyedService<NpgsqlDataSource>(DataSourceKey),
            provider.GetRequiredService<IDocumentStore>(), provider.GetRequiredService<IHttpContextAccessor>(),
            provider.GetRequiredService<SaveOutcomePublisher>(), provider.GetRequiredService<ILogger<PostgresSaveWriter>>()));
        services.AddMarten(options =>
            {
                options.AutoCreateSchemaObjects = AutoCreate.None;
                configure(options);
                options.Events.AddEventType<SaveCommittedEvent>();
            })
            .UseNpgsqlDataSource(DataSourceKey)
            .AddSubscriptionWithServices<SaveOutcomeSubscription>(ServiceLifetime.Singleton)
            .AddAsyncDaemon(daemonMode);
        return services;
    }
}

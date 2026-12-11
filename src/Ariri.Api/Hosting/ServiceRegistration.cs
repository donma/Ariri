using Ariri.Api.Configuration;
using Ariri.Api.ControlPlane;
using Ariri.Api.Hosting;
using Ariri.Core.Admin;
using Ariri.Core.Caching;
using Ariri.Core.Storage;
using Ariri.Sqlite;
using Microsoft.Extensions.Options;

namespace Ariri.Api.Hosting;

public static class ServiceRegistration
{
    public static IServiceCollection AddLegacyStorage(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LegacyOptions>(configuration.GetSection(LegacyOptions.SectionName));
        services.Configure<StorageSection>(configuration.GetSection("Storage"));
        services.Configure<WriterSection>(configuration.GetSection("Writer"));
        services.Configure<CacheSection>(configuration.GetSection("Cache"));

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<LegacyOptions>>().Value;
            options.Validate();
            return options;
        });

        services.AddSingleton(sp => new StorageRuntime(
            sp.GetRequiredService<IOptions<StorageSection>>(),
            sp.GetRequiredService<IOptions<WriterSection>>(),
            sp.GetRequiredService<IOptions<CacheSection>>(),
            sp.GetRequiredService<ILogger<StorageRuntime>>(),
            sp.GetRequiredService<IHostEnvironment>()));

        services.AddSingleton<IStorageEngine>(sp => sp.GetRequiredService<StorageRuntime>().Engine);
        services.AddSingleton<ILegacyReadCache>(sp => sp.GetRequiredService<StorageRuntime>().Engine);
        services.AddSingleton<MetricsCollector>();
        services.AddSingleton<ControlPlaneService>(sp =>
            new ControlPlaneService(sp.GetRequiredService<StorageRuntime>().Engine));

        return services;
    }

    /// <summary>
    /// Control-plane services: persistence, authentication and audit. Kept separate from the legacy
    /// registration so the legacy surface can be reasoned about (and tested) in isolation.
    /// </summary>
    public static IServiceCollection AddControlPlane(this IServiceCollection services)
    {
        services.AddSingleton<ISettingsStore>(sp =>
        {
            var runtime = sp.GetRequiredService<StorageRuntime>();
            return new SqliteSettingsStore(runtime.DatabasePath, runtime.StorageOptions);
        });

        services.AddSingleton<IAdminUserStore>(sp =>
        {
            var runtime = sp.GetRequiredService<StorageRuntime>();
            return new SqliteAdminUserStore(runtime.DatabasePath, runtime.StorageOptions);
        });

        services.AddSingleton<IAuditLog>(sp =>
        {
            var runtime = sp.GetRequiredService<StorageRuntime>();
            return new SqliteAuditLog(runtime.DatabasePath, runtime.StorageOptions);
        });

        services.AddSingleton<ILegacySecretStore>(sp =>
        {
            var runtime = sp.GetRequiredService<StorageRuntime>();
            var options = sp.GetRequiredService<LegacyOptions>();
            return new LegacySecretStore(
                sp.GetRequiredService<ISettingsStore>(),
                options.HashToken,
                options.ClearToken,
                options.SignatureSalt);
        });

        services.AddSingleton<AdminSessionService>();
        services.AddSingleton<AdminAuthService>();

        return services;
    }
}

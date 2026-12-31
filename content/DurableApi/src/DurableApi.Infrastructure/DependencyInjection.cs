using DurableApi.Application.Imports;
using DurableApi.Infrastructure.Health;
using DurableApi.Infrastructure.Persistence;
using DurableApi.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace DurableApi.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddImportInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string connectionStringName = "Postgres")
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(connectionStringName)
            ?? configuration["DATABASE_URL"]
            ?? throw new InvalidOperationException($"Connection string '{connectionStringName}' is not configured.");

        services.TryAddSingleton(TimeProvider.System);

        services.AddDbContext<ImportDbContext>(options =>
            options.UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(ImportDbContext).Assembly.FullName)));

        services.AddScoped<IImportRepository, ImportRepository>();
        services.AddScoped<IWorkerWorkRepository, WorkerWorkRepository>();
        services.TryAddSingleton<IImportTelemetry, ImportTelemetry>();

        var processingSettings = new WorkProcessingSettings
        {
            ChunkSize = configuration.GetValue("Worker:ChunkSize", 100),
            LeaseDuration = TimeSpan.FromSeconds(configuration.GetValue("Worker:LeaseSeconds", 15)),
            HeartbeatInterval = TimeSpan.FromSeconds(configuration.GetValue("Worker:HeartbeatSeconds", 4)),
            PerChunkDelayMs = configuration.GetValue("Worker:PerChunkDelayMs", 0),
        };
        services.TryAddSingleton(processingSettings);

        var retentionSettings = new ImportRetentionSettings
        {
            RetentionWindow = TimeSpan.FromHours(configuration.GetValue("Retention:CompletedHours", 168)),
            TombstoneWindow = TimeSpan.FromHours(configuration.GetValue("Retention:TombstoneHours", 168)),
        };
        services.TryAddSingleton(retentionSettings);

        services.AddScoped<SubmitImportCommandHandler>();
        services.AddScoped<GetOperationQueryHandler>();
        services.AddScoped<GetOperationErrorsQueryHandler>();
        services.AddScoped<CancelOperationCommandHandler>();
        services.AddScoped<ProcessImportWorkCommandHandler>();

        services.AddHealthChecks()
            .AddCheck<PostgresMigrationHealthCheck>("postgres_migrations", tags: ["ready"]);

        return services;
    }

    public static IServiceCollection AddImportTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        string serviceName,
        bool instrumentAspNetCore)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var otlpEndpoint = configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];

        var otel = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(TelemetryNames.ActivitySourceName)
                    .AddNpgsql()
                    .AddHttpClientInstrumentation();

                if (instrumentAspNetCore)
                {
                    tracing.AddAspNetCoreInstrumentation();
                }

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    tracing.AddOtlpExporter();
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(TelemetryNames.MeterName)
                    .AddNpgsqlInstrumentation()
                    .AddHttpClientInstrumentation();

                if (instrumentAspNetCore)
                {
                    metrics.AddAspNetCoreInstrumentation();
                }

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    metrics.AddOtlpExporter();
                }
            });

        _ = otel;
        return services;
    }
}

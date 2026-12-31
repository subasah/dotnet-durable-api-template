using DurableApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DurableApi.Infrastructure.Health;

internal sealed class PostgresMigrationHealthCheck : IHealthCheck
{
    private readonly ImportDbContext _dbContext;

    public PostgresMigrationHealthCheck(ImportDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _dbContext.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
            if (!canConnect)
            {
                return HealthCheckResult.Unhealthy("Cannot connect to PostgreSQL.");
            }

            var pending = await _dbContext.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
            var pendingList = pending.ToList();
            if (pendingList.Count > 0)
            {
                return HealthCheckResult.Unhealthy(
                    $"Pending EF Core migrations detected: {string.Join(", ", pendingList)}");
            }

            return HealthCheckResult.Healthy("PostgreSQL reachable and schema is up to date.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL readiness check failed.", ex);
        }
    }
}

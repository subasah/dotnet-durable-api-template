using DurableApi.Infrastructure;
using DurableApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

return await DurableApi.Migrator.MigratorRunner.RunAsync(args).ConfigureAwait(false);

namespace DurableApi.Migrator
{
    public static class MigratorRunner
    {
        public static async Task<int> RunAsync(string[] args)
        {
            var builder = Host.CreateApplicationBuilder(args);
            builder.Services.AddImportInfrastructure(builder.Configuration);

            using var host = builder.Build();
            var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DurableApi.Migrator");

            using var scope = host.Services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ImportDbContext>();

            var pending = (await dbContext.Database.GetPendingMigrationsAsync().ConfigureAwait(false)).ToList();
            if (pending.Count == 0)
            {
                logger.LogInformation("No pending EF Core migrations.");
                return 0;
            }

            logger.LogInformation(
                "Applying {Count} pending migrations: {Migrations}",
                pending.Count,
                string.Join(", ", pending));

            await dbContext.Database.MigrateAsync().ConfigureAwait(false);
            logger.LogInformation("Migrations applied successfully.");
            return 0;
        }
    }
}

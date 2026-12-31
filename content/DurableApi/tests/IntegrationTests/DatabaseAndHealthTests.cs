using System.Net;
using DurableApi.Infrastructure.Persistence;
using DurableApi.Migrator;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace DurableApi.IntegrationTests;

[Collection("Postgres")]
public sealed class DatabaseAndHealthTests
{
    private readonly IntegrationTestFixture _fixture;

    public DatabaseAndHealthTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Migrator_AppliesMigrationsToEmptyDatabase_AndReadinessTracksPendingMigrations()
    {
        var ct = TestContext.Current.CancellationToken;
        var scratchDb = $"scratch_{Guid.NewGuid():N}";
        var adminBuilder = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString);
        var targetBuilder = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString)
        {
            Database = scratchDb,
        };

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync(ct);
            await using var createCmd = adminConn.CreateCommand();
            createCmd.CommandText = $"CREATE DATABASE \"{scratchDb}\";";
            await createCmd.ExecuteNonQueryAsync(ct);
        }

        try
        {
            await using var factory = new ImportApiWebApplicationFactory(targetBuilder.ConnectionString, new TestClock());
            using var client = factory.CreateClient();

            var liveResp = await client.GetAsync(new Uri("/health/live", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);

            var unreadyResp = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unreadyResp.StatusCode);

            var exitCode = await MigratorRunner.RunAsync([$"--ConnectionStrings:Postgres={targetBuilder.ConnectionString}"]);
            Assert.Equal(0, exitCode);

            var secondExit = await MigratorRunner.RunAsync([$"--ConnectionStrings:Postgres={targetBuilder.ConnectionString}"]);
            Assert.Equal(0, secondExit);

            var readyResp = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
            Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);

            var dbOpts = new DbContextOptionsBuilder<ImportDbContext>()
                .UseNpgsql(targetBuilder.ConnectionString)
                .Options;
            await using var db = new ImportDbContext(dbOpts);
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally
        {
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync(ct);
            await using (var termCmd = adminConn.CreateCommand())
            {
                termCmd.CommandText = $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{scratchDb}';";
                await termCmd.ExecuteNonQueryAsync(ct);
            }

            await using (var dropCmd = adminConn.CreateCommand())
            {
                dropCmd.CommandText = $"DROP DATABASE IF EXISTS \"{scratchDb}\";";
                await dropCmd.ExecuteNonQueryAsync(ct);
            }
        }
    }
}

using System.Globalization;
using System.Text;
using DurableApi.Application.Imports;
using DurableApi.Infrastructure;
using DurableApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace DurableApi.IntegrationTests;

[Collection("Postgres")]
public sealed class SchemaCompatibilityProbeTests
{
    private readonly IntegrationTestFixture _fixture;

    public SchemaCompatibilityProbeTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task UpgradeFromPreviousSchemaFixture_SupportsPreviousAndCurrentProbes_AndBreakingProbeFails()
    {
        var ct = TestContext.Current.CancellationToken;
        var upgradeDb = $"compat_{Guid.NewGuid():N}";
        var adminBuilder = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString);
        var upgradeBuilder = new NpgsqlConnectionStringBuilder(_fixture.ConnectionString)
        {
            Database = upgradeDb,
        };

        await CreateDatabaseAsync(adminBuilder.ConnectionString, upgradeDb, ct);
        try
        {
            var seededOpId = await ApplyV0SchemaAndSeedAsync(upgradeBuilder.ConnectionString, ct);

            // 3. Apply current EF Core migrations (v0 -> v1).
            var dbOpts = new DbContextOptionsBuilder<ImportDbContext>()
                .UseNpgsql(upgradeBuilder.ConnectionString)
                .Options;
            await using (var db = new ImportDbContext(dbOpts))
            {
                await db.Database.MigrateAsync(ct);
            }

            // 4. Previous-contract read & write probes on upgraded database.
            Assert.True(await RunV0ReadProbeAsync(upgradeBuilder.ConnectionString, seededOpId, ct));
            await SeedV0OperationAsync(upgradeBuilder.ConnectionString, Guid.NewGuid(), "v0-after-upgrade-01", ct);

            // 5. Current-contract read & write probes on upgraded database.
            await RunCurrentContractProbesAsync(upgradeBuilder.ConnectionString, seededOpId, ct);

            // 6. Breaking-change probe: dropping a v0 column breaks v0 read probe.
            await using (var conn = new NpgsqlConnection(upgradeBuilder.ConnectionString))
            {
                await conn.OpenAsync(ct);
                await using var breakCmd = conn.CreateCommand();
                breakCmd.CommandText = "ALTER TABLE import_operations DROP COLUMN declared_row_count;";
                await breakCmd.ExecuteNonQueryAsync(ct);
            }

            await Assert.ThrowsAsync<PostgresException>(() =>
                RunV0ReadProbeAsync(upgradeBuilder.ConnectionString, seededOpId, ct));
        }
        finally
        {
            await DropDatabaseAsync(adminBuilder.ConnectionString, upgradeDb, ct);
        }
    }

    private static async Task<Guid> ApplyV0SchemaAndSeedAsync(
        string connectionString,
        CancellationToken ct)
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "previous-schema-v0.sql");
        var v0Sql = await File.ReadAllTextAsync(fixturePath, ct);

        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync(ct);
            await using var schemaCmd = conn.CreateCommand();
            schemaCmd.CommandText = v0Sql;
            await schemaCmd.ExecuteNonQueryAsync(ct);
        }

        var seededOpId = Guid.NewGuid();
        await SeedV0OperationAsync(connectionString, seededOpId, "v0-seeded-key-01", ct);
        return seededOpId;
    }

    private static async Task RunCurrentContractProbesAsync(
        string connectionString,
        Guid seededOpId,
        CancellationToken ct)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ConnectionStrings:Postgres"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddImportInfrastructure(config);
        await using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var getHandler = scope.ServiceProvider.GetRequiredService<GetOperationQueryHandler>();
        var readSeededByCurrent = await getHandler.HandleAsync("tenant-v0", seededOpId, ct);
        Assert.Equal(OperationLookupOutcome.Found, readSeededByCurrent.Outcome);
        Assert.Equal("succeeded", readSeededByCurrent.Operation!.Status);

        var submitHandler = scope.ServiceProvider.GetRequiredService<SubmitImportCommandHandler>();
        var currentSubmit = await submitHandler.HandleAsync(
            new SubmitImportCommand("tenant-v1", "v1-probe-key-0001", "v1.csv", Encoding.UTF8.GetBytes("sku,quantity,unit_price\nSKU-V1,3,12.50\n"), null),
            ct);
        Assert.Equal(SubmitImportOutcome.Created, currentSubmit.Outcome);

        var worker = scope.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
        var workerOutcome = await worker.ProcessNextAsync("compat-worker", ct);
        Assert.Equal(WorkIterationOutcome.Completed, workerOutcome);
    }

    private static async Task SeedV0OperationAsync(
        string connectionString,
        Guid operationId,
        string idempotencyKey,
        CancellationToken ct)
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO import_operations (
                id, tenant_id, idempotency_key, payload_sha256, original_file_name,
                byte_length, declared_row_count, status, version,
                processed_rows, accepted_rows, rejected_rows,
                result_id, error_code, trace_parent,
                created_at, updated_at, completed_at, expires_at, tombstone_until
            )
            VALUES (
                @id, 'tenant-v0', @key, @sha, 'v0.csv',
                40, 1, 'succeeded', 3,
                1, 1, 0,
                @result_id, NULL, NULL,
                @now, @now, @now, NULL, NULL
            );
            INSERT INTO import_work_items (
                operation_id, tenant_id, state, lease_owner, lease_expires_at,
                lease_generation, available_at, created_at, updated_at
            )
            VALUES (
                @id, 'tenant-v0', 'completed', 'v0-worker', NULL,
                1, @now, @now, @now
            );
            """;
        cmd.Parameters.AddWithValue("id", operationId);
        cmd.Parameters.AddWithValue("key", idempotencyKey);
        cmd.Parameters.AddWithValue("sha", new string('a', 64));
        cmd.Parameters.AddWithValue("result_id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("now", now);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> RunV0ReadProbeAsync(string connectionString, Guid operationId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, declared_row_count, status, version
            FROM import_operations
            WHERE id = @id AND tenant_id = 'tenant-v0';
            """;
        cmd.Parameters.AddWithValue("id", operationId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct);
    }

    private static async Task CreateDatabaseAsync(string adminConn, string dbName, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.Create(CultureInfo.InvariantCulture, $"CREATE DATABASE \"{dbName}\";");
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task DropDatabaseAsync(string adminConn, string dbName, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync(ct);
        await using (var termCmd = conn.CreateCommand())
        {
            termCmd.CommandText = $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}';";
            await termCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var dropCmd = conn.CreateCommand())
        {
            dropCmd.CommandText = $"DROP DATABASE IF EXISTS \"{dbName}\";";
            await dropCmd.ExecuteNonQueryAsync(ct);
        }
    }
}

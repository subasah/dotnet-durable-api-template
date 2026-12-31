using System.Text;
using DurableApi.Application.Imports;
using DurableApi.Domain.Imports;
using DurableApi.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

namespace DurableApi.IntegrationTests;

[Collection("Postgres")]
public sealed class WorkerConcurrencyAndCrashTests : IAsyncLifetime
{
    private readonly IntegrationTestFixture _fixture;

    public WorkerConcurrencyAndCrashTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _fixture.ResetDatabaseAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task TwoWorkersRacing_OnlyOneClaimsAndCommits()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        await using var sp = BuildWorkerServiceProvider(clock, chunkSize: 10);

        var opId = await SubmitDirectlyAsync(sp, "tenant-race", "race-key-0001", "sku,quantity,unit_price\nSKU-1,1,10.00\nSKU-2,2,20.00\n", ct);

        using var scope1 = sp.CreateScope();
        using var scope2 = sp.CreateScope();
        var worker1 = scope1.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
        var worker2 = scope2.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();

        var outcomes = await Task.WhenAll(
            worker1.ProcessNextAsync("worker-1", ct),
            worker2.ProcessNextAsync("worker-2", ct));

        Assert.Single(outcomes, static o => o == WorkIterationOutcome.Completed);
        Assert.Single(outcomes, static o => o == WorkIterationOutcome.NoWorkAvailable);
        Assert.Equal(2, await CountAcceptedLinesAsync(opId, ct));
    }

    [Fact]
    public async Task StaleWorkerCommit_IsRejectedAfterLeaseReclaim()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        await using var sp = BuildWorkerServiceProvider(clock, chunkSize: 2, leaseSeconds: 10);

        var csv = "sku,quantity,unit_price\nSKU-1,1,10.00\nSKU-2,2,20.00\n";
        var opId = await SubmitDirectlyAsync(sp, "tenant-stale", "stale-key-0001", csv, ct);

        ClaimedWork? staleClaim;
        using (var scope1 = sp.CreateScope())
        {
            var workRepo = scope1.ServiceProvider.GetRequiredService<IWorkerWorkRepository>();
            staleClaim = await workRepo.ClaimNextWorkAsync("worker-stale", TimeSpan.FromSeconds(10), clock.GetUtcNow(), ct);
        }

        Assert.NotNull(staleClaim);
        Assert.Equal(1, staleClaim.LeaseGeneration);

        using (var hbScope = sp.CreateScope())
        {
            var workRepo = hbScope.ServiceProvider.GetRequiredService<IWorkerWorkRepository>();
            Assert.True(await workRepo.HeartbeatLeaseAsync(opId, 1, "worker-stale", TimeSpan.FromSeconds(10), clock.GetUtcNow(), ct));
            Assert.False(await workRepo.HeartbeatLeaseAsync(opId, 99, "worker-stale", TimeSpan.FromSeconds(10), clock.GetUtcNow(), ct));
        }

        // Lease expires; worker-2 reclaims (generation 2) and completes.
        clock.Advance(TimeSpan.FromSeconds(15));
        using (var scope2 = sp.CreateScope())
        {
            var worker2 = scope2.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
            var outcome = await worker2.ProcessNextAsync("worker-fresh", ct);
            Assert.Equal(WorkIterationOutcome.Completed, outcome);
        }

        // Stale worker wakes up and attempts to commit with generation 1 -> rejected.
        using (var scope3 = sp.CreateScope())
        {
            var workRepo = scope3.ServiceProvider.GetRequiredService<IWorkerWorkRepository>();
            var chunkOutcome = await workRepo.CommitRowChunkAsync(
                opId,
                "tenant-stale",
                staleClaim.LeaseGeneration,
                [new ValidatedOrderLine(1, "SKU-1", 1, 10m)],
                [],
                1,
                1,
                0,
                clock.GetUtcNow(),
                ct);
            Assert.Equal(ChunkCommitOutcome.LeaseLost, chunkOutcome);

            var completeOk = await workRepo.CompleteOperationAsync(
                opId,
                staleClaim.LeaseGeneration,
                Guid.NewGuid(),
                2,
                2,
                0,
                clock.GetUtcNow(),
                TimeSpan.FromHours(24),
                TimeSpan.FromHours(24),
                ct);
            Assert.False(completeOk);
        }

        Assert.Equal(2, await CountAcceptedLinesAsync(opId, ct));
    }

    [Fact]
    public async Task CrashAfterPartialCheckpoint_ResumesWithoutDuplicatingAcceptedRows()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        await using var sp = BuildWorkerServiceProvider(clock, chunkSize: 2, leaseSeconds: 10);

        const string csv =
            "sku,quantity,unit_price\n" +
            "SKU-1,1,10.00\n" +
            "SKU-2,2,20.00\n" +
            "SKU-1,3,30.00\n" +
            "SKU-3,4,40.00\n";

        var opId = await SubmitDirectlyAsync(sp, "tenant-crash", "crash-key-0001", csv, ct);

        // Worker A claims and commits first 2 rows, then crashes without completing.
        using (var scope1 = sp.CreateScope())
        {
            var workRepo = scope1.ServiceProvider.GetRequiredService<IWorkerWorkRepository>();
            var claimed = await workRepo.ClaimNextWorkAsync("worker-a", TimeSpan.FromSeconds(10), clock.GetUtcNow(), ct);
            Assert.NotNull(claimed);

            var chunk1 = await workRepo.CommitRowChunkAsync(
                opId,
                "tenant-crash",
                claimed.LeaseGeneration,
                [new ValidatedOrderLine(1, "SKU-1", 1, 10m), new ValidatedOrderLine(2, "SKU-2", 2, 20m)],
                [],
                processedRows: 2,
                acceptedRows: 2,
                rejectedRows: 0,
                clock.GetUtcNow(),
                ct);
            Assert.Equal(ChunkCommitOutcome.Committed, chunk1);
        }

        clock.Advance(TimeSpan.FromSeconds(15));

        // Worker B reclaims and resumes from row 3, catching duplicate SKU-1 on row 3 and accepting SKU-3 on row 4.
        using (var scope2 = sp.CreateScope())
        {
            var workerB = scope2.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
            var outcome = await workerB.ProcessNextAsync("worker-b", ct);
            Assert.Equal(WorkIterationOutcome.Completed, outcome);
        }

        using (var scope3 = sp.CreateScope())
        {
            var getHandler = scope3.ServiceProvider.GetRequiredService<GetOperationQueryHandler>();
            var op = await getHandler.HandleAsync("tenant-crash", opId, ct);
            Assert.Equal("succeeded", op.Operation!.Status);
            Assert.Equal(4, op.Operation.Progress.ProcessedRows);
            Assert.Equal(3, op.Operation.Progress.AcceptedRows);
            Assert.Equal(1, op.Operation.Progress.RejectedRows);
        }

        Assert.Equal(3, await CountAcceptedLinesAsync(opId, ct));
    }

    private ServiceProvider BuildWorkerServiceProvider(TestClock clock, int chunkSize, int leaseSeconds = 15)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["ConnectionStrings:Postgres"] = _fixture.ConnectionString,
                ["Worker:ChunkSize"] = chunkSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Worker:LeaseSeconds"] = leaseSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Worker:HeartbeatSeconds"] = "4",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddImportInfrastructure(config);
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(clock);
        return services.BuildServiceProvider();
    }

    private static async Task<Guid> SubmitDirectlyAsync(
        ServiceProvider sp,
        string tenantId,
        string key,
        string csv,
        CancellationToken ct)
    {
        using var scope = sp.CreateScope();
        var submit = scope.ServiceProvider.GetRequiredService<SubmitImportCommandHandler>();
        var res = await submit.HandleAsync(
            new SubmitImportCommand(tenantId, key, "orders.csv", Encoding.UTF8.GetBytes(csv), null),
            ct);
        return res.Operation!.Id;
    }

    private async Task<int> CountAcceptedLinesAsync(Guid operationId, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_fixture.ConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM accepted_order_lines WHERE operation_id = @op_id;";
        cmd.Parameters.AddWithValue("op_id", operationId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}

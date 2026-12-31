using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DurableApi.Application.Imports;
using DurableApi.Benchmark;
using DurableApi.Infrastructure;
using DurableApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.PostgreSql;

const int RowCount = 2_000;
const int WarmupRuns = 1;
const int Repetitions = 3;

var outputPath = args.Length > 0 ? args[0] : "benchmark-results.json";
var explicitConnection = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");

PostgreSqlContainer? container = null;
string connectionString;

if (string.IsNullOrWhiteSpace(explicitConnection))
{
    container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("durableapi_bench")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();
    await container.StartAsync().ConfigureAwait(false);
    connectionString = container.GetConnectionString();
}
else
{
    connectionString = explicitConnection;
}

try
{
    var dbOpts = new DbContextOptionsBuilder<ImportDbContext>().UseNpgsql(connectionString).Options;
    var db = new ImportDbContext(dbOpts);
    await using (db.ConfigureAwait(false))
    {
        await db.Database.MigrateAsync().ConfigureAwait(false);
    }

    var csvBytes = BuildSyntheticCsv(RowCount);

    for (var w = 0; w < WarmupRuns; w++)
    {
        _ = await RunThroughputIterationAsync(connectionString, csvBytes, $"warmup-{w}").ConfigureAwait(false);
    }

    var throughputs = new List<double>(Repetitions);
    var recoveriesMs = new List<double>(Repetitions);

    for (var r = 0; r < Repetitions; r++)
    {
        var rowsPerSec = await RunThroughputIterationAsync(connectionString, csvBytes, $"run-{r}").ConfigureAwait(false);
        throughputs.Add(rowsPerSec);

        var recoveryMs = await RunRestartRecoveryIterationAsync(connectionString, csvBytes, $"rec-{r}").ConfigureAwait(false);
        recoveriesMs.Add(recoveryMs);
    }

    var result = new
    {
        commit = GetGitCommit(),
        sdk = GetDotNetSdkVersion(),
        framework = RuntimeInformation.FrameworkDescription,
        cpu = new
        {
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            logicalCores = Environment.ProcessorCount,
            os = RuntimeInformation.OSDescription,
        },
        rowCount = RowCount,
        warmup = WarmupRuns,
        repetitions = Repetitions,
        throughputRowsPerSec = Math.Round(throughputs.Average(), 2),
        restartRecoveryMs = Math.Round(recoveriesMs.Average(), 2),
        throughputSamples = throughputs.Select(x => Math.Round(x, 2)).ToArray(),
        restartRecoverySamplesMs = recoveriesMs.Select(x => Math.Round(x, 2)).ToArray(),
        recordedAtUtc = DateTimeOffset.UtcNow,
    };

    var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
    await File.WriteAllTextAsync(outputPath, json).ConfigureAwait(false);
    Console.WriteLine(json);
}
finally
{
    if (container is not null)
    {
        await container.DisposeAsync().ConfigureAwait(false);
    }
}

static async Task<double> RunThroughputIterationAsync(string connectionString, byte[] csvBytes, string suffix)
{
    using var sp = BuildProvider(connectionString, new BenchmarkClock(), chunkSize: 250, leaseSeconds: 30);
    using var scope = sp.CreateScope();

    var submit = scope.ServiceProvider.GetRequiredService<SubmitImportCommandHandler>();
    var worker = scope.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();

    await submit.HandleAsync(
        new SubmitImportCommand("tenant-bench", $"bench-{suffix}-{Guid.NewGuid():N}", "bench.csv", csvBytes, null),
        CancellationToken.None).ConfigureAwait(false);

    var sw = Stopwatch.StartNew();
    var outcome = await worker.ProcessNextAsync($"bench-worker-{suffix}", CancellationToken.None).ConfigureAwait(false);
    sw.Stop();

    if (outcome != WorkIterationOutcome.Completed)
    {
        throw new InvalidOperationException($"Expected Completed, got {outcome}.");
    }

    return RowCount / sw.Elapsed.TotalSeconds;
}

static async Task<double> RunRestartRecoveryIterationAsync(string connectionString, byte[] csvBytes, string suffix)
{
    var clock = new BenchmarkClock();
    using var sp = BuildProvider(connectionString, clock, chunkSize: 500, leaseSeconds: 10);
    using var scope1 = sp.CreateScope();

    var submit = scope1.ServiceProvider.GetRequiredService<SubmitImportCommandHandler>();
    var workRepo = scope1.ServiceProvider.GetRequiredService<IWorkerWorkRepository>();

    var submitted = await submit.HandleAsync(
        new SubmitImportCommand("tenant-bench", $"rec-{suffix}-{Guid.NewGuid():N}", "bench.csv", csvBytes, null),
        CancellationToken.None).ConfigureAwait(false);

    var claimed = await workRepo.ClaimNextWorkAsync("crash-worker", TimeSpan.FromSeconds(10), clock.GetUtcNow(), CancellationToken.None)
        .ConfigureAwait(false)
        ?? throw new InvalidOperationException("Failed to claim work for recovery benchmark.");

    // Simulate 1 committed checkpoint before worker death.
    var firstBatch = DurableApi.Domain.Imports.CsvParser.ParseDataRows(csvBytes)
        .Take(500)
        .Select(r => new DurableApi.Domain.Imports.ValidatedOrderLine(r.RowNumber, r.Sku, int.Parse(r.QuantityRaw, CultureInfo.InvariantCulture), decimal.Parse(r.UnitPriceRaw, CultureInfo.InvariantCulture)))
        .ToList();

    _ = await workRepo.CommitRowChunkAsync(
        submitted.Operation!.Id,
        "tenant-bench",
        claimed.LeaseGeneration,
        firstBatch,
        [],
        500,
        500,
        0,
        clock.GetUtcNow(),
        CancellationToken.None).ConfigureAwait(false);

    clock.Advance(TimeSpan.FromSeconds(15));

    using var scope2 = sp.CreateScope();
    var recoveryWorker = scope2.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
    var sw = Stopwatch.StartNew();
    var outcome = await recoveryWorker.ProcessNextAsync($"recovery-worker-{suffix}", CancellationToken.None).ConfigureAwait(false);
    sw.Stop();

    if (outcome != WorkIterationOutcome.Completed)
    {
        throw new InvalidOperationException($"Recovery expected Completed, got {outcome}.");
    }

    return sw.Elapsed.TotalMilliseconds;
}

static ServiceProvider BuildProvider(string connectionString, BenchmarkClock clock, int chunkSize, int leaseSeconds)
{
    var config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ConnectionStrings:Postgres"] = connectionString,
            ["Worker:ChunkSize"] = chunkSize.ToString(CultureInfo.InvariantCulture),
            ["Worker:LeaseSeconds"] = leaseSeconds.ToString(CultureInfo.InvariantCulture),
            ["Worker:HeartbeatSeconds"] = "5",
        })
        .Build();

    var services = new ServiceCollection();
    services.AddLogging();
    services.AddImportInfrastructure(config);
    services.RemoveAll<TimeProvider>();
    services.AddSingleton<TimeProvider>(clock);
    return services.BuildServiceProvider();
}

static byte[] BuildSyntheticCsv(int rows)
{
    var sb = new StringBuilder("sku,quantity,unit_price\n");
    for (var i = 1; i <= rows; i++)
    {
        sb.Append(CultureInfo.InvariantCulture, $"BENCH-SKU-{i:00000},{(i % 20) + 1},19.95\n");
    }

    return Encoding.UTF8.GetBytes(sb.ToString());
}

static string GetGitCommit() => RunShortProcess("git", "rev-parse --short HEAD") ?? "uncommitted";

static string GetDotNetSdkVersion() => RunShortProcess("dotnet", "--version") ?? RuntimeInformation.FrameworkDescription;

static string? RunShortProcess(string fileName, string arguments)
{
    try
    {
        using var proc = Process.Start(new ProcessStartInfo(fileName, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        });
        if (proc is null)
        {
            return null;
        }

        var output = proc.StandardOutput.ReadToEnd().Trim();
        proc.WaitForExit(3000);
        return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) ? output : null;
    }
    catch (Exception)
    {
        return null;
    }
}

namespace DurableApi.Benchmark
{
    internal sealed class BenchmarkClock : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 2, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }
}

using System.Net;
using System.Text;
using DurableApi.Application.Imports;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DurableApi.IntegrationTests;

[Collection("Postgres")]
public sealed class WorkerHostIntegrationTests : IAsyncLifetime
{
    private readonly IntegrationTestFixture _fixture;

    public WorkerHostIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _fixture.ResetDatabaseAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task WorkerHost_ExposesHealthAndProcessesQueuedImport()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var workerFactory = new WorkerWebApplicationFactory(_fixture.ConnectionString);
        using var workerClient = workerFactory.CreateClient();

        var live = await workerClient.GetAsync(new Uri("/health/live", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var ready = await workerClient.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        Guid opId;
        using (var scope = workerFactory.Services.CreateScope())
        {
            var submit = scope.ServiceProvider.GetRequiredService<SubmitImportCommandHandler>();
            var res = await submit.HandleAsync(
                new SubmitImportCommand(
                    "tenant-worker-host",
                    "worker-host-key-01",
                    "orders.csv",
                    Encoding.UTF8.GetBytes("sku,quantity,unit_price\nSKU-WH-1,2,15.00\n"),
                    null),
                ct);
            opId = res.Operation!.Id;
        }

        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        OperationContract? terminal = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var scope = workerFactory.Services.CreateScope();
            var getHandler = scope.ServiceProvider.GetRequiredService<GetOperationQueryHandler>();
            var lookup = await getHandler.HandleAsync("tenant-worker-host", opId, ct);
            if (string.Equals(lookup.Operation?.Status, "succeeded", StringComparison.Ordinal))
            {
                terminal = lookup.Operation;
                break;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        }

        Assert.NotNull(terminal);
        Assert.Equal(1, terminal.Progress.AcceptedRows);
    }

    private sealed class WorkerWebApplicationFactory : WebApplicationFactory<DurableApi.Worker.Program>
    {
        private readonly string _connectionString;

        public WorkerWebApplicationFactory(string connectionString)
        {
            _connectionString = connectionString;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Postgres", _connectionString);
            builder.UseSetting("Worker:PollIntervalMs", "50");
        }
    }
}

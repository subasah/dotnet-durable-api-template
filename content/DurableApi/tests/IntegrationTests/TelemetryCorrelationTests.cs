using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using DurableApi.Application.Imports;
using DurableApi.Infrastructure.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Xunit;

namespace DurableApi.IntegrationTests;

[Collection("Postgres")]
public sealed class TelemetryCorrelationTests : IAsyncLifetime
{
    private readonly IntegrationTestFixture _fixture;

    public TelemetryCorrelationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _fixture.ResetDatabaseAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task WorkerProcessingSpan_LinksToSubmitTraceId_WithoutFakeParentChild()
    {
        var ct = TestContext.Current.CancellationToken;
        var exportedActivities = new List<Activity>();

        await using var factory = _fixture.CreateApiFactory(
            configureServices: services => services.AddOpenTelemetry()
                .WithTracing(tracing => tracing
                    .AddSource(TelemetryNames.ActivitySourceName)
                    .AddInMemoryExporter(exportedActivities)));

        using var client = factory.CreateClient();

        using var multipart = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes("sku,quantity,unit_price\nSKU-1,1,9.99\n"));
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        multipart.Add(fileContent, "file", "otel.csv");

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/imports");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        req.Headers.Add(TestAuthHandler.TenantHeader, "tenant-otel");
        req.Headers.Add(TestAuthHandler.ScopeHeader, "orders.import");
        req.Headers.Add("Idempotency-Key", "otel-key-0001");
        req.Content = multipart;

        var response = await client.SendAsync(req, ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<OperationContract>(ct))!;

        using (var scope = factory.Services.CreateScope())
        {
            var worker = scope.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
            var outcome = await worker.ProcessNextAsync("otel-worker", ct);
            Assert.Equal(WorkIterationOutcome.Completed, outcome);
        }

        var tracerProvider = factory.Services.GetRequiredService<TracerProvider>();
        tracerProvider.ForceFlush();

        var submitSpan = Assert.Single(exportedActivities, a =>
            string.Equals(a.OperationName, "import.submit", StringComparison.Ordinal)
            && string.Equals(a.GetTagItem("operation.id")?.ToString(), created.Id.ToString(), StringComparison.Ordinal));

        var processSpan = Assert.Single(exportedActivities, a =>
            string.Equals(a.OperationName, "import.process", StringComparison.Ordinal)
            && string.Equals(a.GetTagItem("operation.id")?.ToString(), created.Id.ToString(), StringComparison.Ordinal));

        Assert.Equal(default, processSpan.ParentSpanId);
        Assert.NotEqual(submitSpan.TraceId, processSpan.TraceId);
        Assert.Contains(processSpan.Links, link => link.Context.TraceId == submitSpan.TraceId);
    }
}

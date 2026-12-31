using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using DurableApi.Application.Imports;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DurableApi.IntegrationTests;

[Collection("Postgres")]
public sealed class ImportApiContractTests : IAsyncLifetime
{
    private readonly IntegrationTestFixture _fixture;

    public ImportApiContractTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _fixture.ResetDatabaseAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task Auth_MissingInvalidOrIncompleteClaims_Returns401()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = _fixture.CreateApiFactory();
        using var client = factory.CreateClient();

        var unauth = await client.GetAsync(new Uri($"/api/operations/{Guid.NewGuid()}", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        using var badTokenReq = new HttpRequestMessage(HttpMethod.Get, $"/api/operations/{Guid.NewGuid()}");
        badTokenReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "invalid");
        var badToken = await client.SendAsync(badTokenReq, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, badToken.StatusCode);

        using var missingTenantReq = new HttpRequestMessage(HttpMethod.Get, $"/api/operations/{Guid.NewGuid()}");
        missingTenantReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "ok");
        missingTenantReq.Headers.Add(TestAuthHandler.ScopeHeader, "orders.import");
        var missingTenant = await client.SendAsync(missingTenantReq, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, missingTenant.StatusCode);

        using var missingScopeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/operations/{Guid.NewGuid()}");
        missingScopeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "ok");
        missingScopeReq.Headers.Add(TestAuthHandler.TenantHeader, "tenant-a");
        var missingScope = await client.SendAsync(missingScopeReq, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, missingScope.StatusCode);
    }

    [Fact]
    public async Task Submit_ValidatesIntake_IdempotencyReplay_Conflict_AndTenantIsolation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = _fixture.CreateApiFactory();
        using var client = factory.CreateClient();

        var invalidResp = await PostCsvAsync(client, "tenant-a", "key-bad-001", "sku,wrong\nA,1\n", ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResp.StatusCode);

        var csv = "sku,quantity,unit_price\nSKU-1,2,10.50\n";
        var accepted = await PostCsvAsync(client, "tenant-a", "idem-key-0001", csv, ct);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal("2", accepted.Headers.GetValues("Retry-After").Single());
        var op1 = await accepted.Content.ReadFromJsonAsync<OperationContract>(ct);
        Assert.NotNull(op1);
        Assert.Equal($"/api/operations/{op1.Id}", accepted.Headers.Location?.ToString());

        var replay = await PostCsvAsync(client, "tenant-a", "idem-key-0001", csv, ct);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var opReplay = await replay.Content.ReadFromJsonAsync<OperationContract>(ct);
        Assert.Equal(op1.Id, opReplay!.Id);

        var conflict = await PostCsvAsync(client, "tenant-a", "idem-key-0001", "sku,quantity,unit_price\nSKU-2,3,11.00\n", ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var otherTenantSameKey = await PostCsvAsync(client, "tenant-b", "idem-key-0001", csv, ct);
        Assert.Equal(HttpStatusCode.Accepted, otherTenantSameKey.StatusCode);
        var opTenantB = await otherTenantSameKey.Content.ReadFromJsonAsync<OperationContract>(ct);
        Assert.NotEqual(op1.Id, opTenantB!.Id);

        using var crossTenantGet = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{op1.Id}", "tenant-b");
        var crossGetResp = await client.SendAsync(crossTenantGet, ct);
        Assert.Equal(HttpStatusCode.NotFound, crossGetResp.StatusCode);

        using var crossTenantErrors = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{op1.Id}/errors", "tenant-b");
        var crossErrorsResp = await client.SendAsync(crossTenantErrors, ct);
        Assert.Equal(HttpStatusCode.NotFound, crossErrorsResp.StatusCode);

        using var crossTenantDelete = CreateAuthedRequest(HttpMethod.Delete, $"/api/operations/{op1.Id}", "tenant-b");
        var crossDeleteResp = await client.SendAsync(crossTenantDelete, ct);
        Assert.Equal(HttpStatusCode.NotFound, crossDeleteResp.StatusCode);
    }

    [Fact]
    public async Task MixedCsv_ProcessesErrors_AllInvalidStillSucceeds_CancelAndRetentionWork()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        await using var factory = _fixture.CreateApiFactory(clock);
        using var client = factory.CreateClient();

        const string mixedCsv =
            "sku,quantity,unit_price\n" +
            "SKU-1,2,19.99\n" +
            "BAD SKU,5,10.00\n" +
            "SKU-1,3,19.99\n" +
            "SKU-2,0,10.00\n" +
            "SKU-3,1,0\n" +
            "SKU-4,4,25.50\n";

        var submitResp = await PostCsvAsync(client, "tenant-a", "mixed-key-0001", mixedCsv, ct);
        Assert.Equal(HttpStatusCode.Accepted, submitResp.StatusCode);
        var created = (await submitResp.Content.ReadFromJsonAsync<OperationContract>(ct))!;

        using (var scope = factory.Services.CreateScope())
        {
            var worker = scope.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
            var outcome = await worker.ProcessNextAsync("test-worker-1", ct);
            Assert.Equal(WorkIterationOutcome.Completed, outcome);
        }

        using var getReq = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{created.Id}", "tenant-a");
        var getResp = await client.SendAsync(getReq, ct);
        Assert.Equal(HttpStatusCode.OK, getResp.StatusCode);
        var completed = (await getResp.Content.ReadFromJsonAsync<OperationContract>(ct))!;
        Assert.Equal("succeeded", completed.Status);
        Assert.Equal(6, completed.Progress.ProcessedRows);
        Assert.Equal(2, completed.Progress.AcceptedRows);
        Assert.Equal(4, completed.Progress.RejectedRows);
        Assert.NotNull(completed.Result);

        using var errReq = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{created.Id}/errors?page=1&pageSize=2", "tenant-a");
        var errResp = await client.SendAsync(errReq, ct);
        Assert.Equal(HttpStatusCode.OK, errResp.StatusCode);
        var paged = (await errResp.Content.ReadFromJsonAsync<PagedRowErrorsContract>(ct))!;
        Assert.Equal(4, paged.TotalCount);
        Assert.Equal(2, paged.Items.Count);
        Assert.Equal(2, paged.Items[0].RowNumber);

        await VerifyTerminalCancelAndRetentionAsync(client, factory, clock, created.Id, ct);
    }

    private static async Task VerifyTerminalCancelAndRetentionAsync(
        HttpClient client,
        ImportApiWebApplicationFactory factory,
        TestClock clock,
        Guid succeededId,
        CancellationToken ct)
    {
        // Cancel on already succeeded stays succeeded.
        using var cancelDoneReq = CreateAuthedRequest(HttpMethod.Delete, $"/api/operations/{succeededId}", "tenant-a");
        var cancelDoneResp = await client.SendAsync(cancelDoneReq, ct);
        Assert.Equal(HttpStatusCode.Accepted, cancelDoneResp.StatusCode);
        var afterCancelDone = (await cancelDoneResp.Content.ReadFromJsonAsync<OperationContract>(ct))!;
        Assert.Equal("succeeded", afterCancelDone.Status);

        // Cancel queued operation -> worker transitions to cancelled.
        var queuedResp = await PostCsvAsync(client, "tenant-a", "cancel-key-0001", "sku,quantity,unit_price\nSKU-9,1,1.00\n", ct);
        var queuedOp = (await queuedResp.Content.ReadFromJsonAsync<OperationContract>(ct))!;
        using var cancelReq = CreateAuthedRequest(HttpMethod.Delete, $"/api/operations/{queuedOp.Id}", "tenant-a");
        var cancelResp = await client.SendAsync(cancelReq, ct);
        Assert.Equal(HttpStatusCode.Accepted, cancelResp.StatusCode);
        var cancelRequested = (await cancelResp.Content.ReadFromJsonAsync<OperationContract>(ct))!;
        Assert.Equal("cancel_requested", cancelRequested.Status);

        using (var scope = factory.Services.CreateScope())
        {
            var worker = scope.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
            var outcome = await worker.ProcessNextAsync("test-worker-1", ct);
            Assert.Equal(WorkIterationOutcome.Cancelled, outcome);
        }

        // Retention: advance 25 hours -> 410 Gone; advance another 24 hours -> 404 Not Found.
        clock.Advance(TimeSpan.FromHours(25));
        using var goneReq = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{succeededId}", "tenant-a");
        var goneResp = await client.SendAsync(goneReq, ct);
        Assert.Equal(HttpStatusCode.Gone, goneResp.StatusCode);

        clock.Advance(TimeSpan.FromHours(24));
        using var purgedReq = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{succeededId}", "tenant-a");
        var purgedResp = await client.SendAsync(purgedReq, ct);
        Assert.Equal(HttpStatusCode.NotFound, purgedResp.StatusCode);

        await VerifyEndpointEdgeBranchesAsync(client, factory, clock, ct);
    }

    private static async Task VerifyEndpointEdgeBranchesAsync(
        HttpClient client,
        ImportApiWebApplicationFactory factory,
        TestClock clock,
        CancellationToken ct)
    {
        // Unknown operation -> 404 across GET, errors, DELETE
        var missingId = Guid.NewGuid();
        using var missingGet = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{missingId}", "tenant-a");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(missingGet, ct)).StatusCode);

        using var missingErr = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{missingId}/errors", "tenant-a");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(missingErr, ct)).StatusCode);

        using var missingDel = CreateAuthedRequest(HttpMethod.Delete, $"/api/operations/{missingId}", "tenant-a");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(missingDel, ct)).StatusCode);

        // Non-multipart POST -> 400
        using var nonMultipart = CreateAuthedRequest(HttpMethod.Post, "/api/imports", "tenant-a");
        nonMultipart.Content = new StringContent("plain text");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(nonMultipart, ct)).StatusCode);

        // Missing 'file' field -> 400
        using var wrongFieldForm = new MultipartFormDataContent();
        wrongFieldForm.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("sku,quantity,unit_price\n")), "other", "a.csv");
        using var wrongFieldReq = CreateAuthedRequest(HttpMethod.Post, "/api/imports", "tenant-a");
        wrongFieldReq.Headers.Add("Idempotency-Key", "edge-key-0001");
        wrongFieldReq.Content = wrongFieldForm;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(wrongFieldReq, ct)).StatusCode);

        // > 1 MiB file -> 400
        var tooBig = new byte[(1024 * 1024) + 10];
        Array.Fill(tooBig, (byte)'a');
        using var bigForm = new MultipartFormDataContent();
        bigForm.Add(new ByteArrayContent(tooBig), "file", "big.csv");
        using var bigReq = CreateAuthedRequest(HttpMethod.Post, "/api/imports", "tenant-a");
        bigReq.Headers.Add("Idempotency-Key", "edge-key-0002");
        bigReq.Content = bigForm;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(bigReq, ct)).StatusCode);

        // Advance clock past retention for an operation and verify 410 Gone across GET, errors, DELETE
        var opResp = await PostCsvAsync(client, "tenant-a", "edge-key-0003", "sku,quantity,unit_price\nBAD SKU,1,5.00\n", ct);
        var op = (await opResp.Content.ReadFromJsonAsync<OperationContract>(ct))!;
        using (var scope = factory.Services.CreateScope())
        {
            var worker = scope.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
            Assert.Equal(WorkIterationOutcome.Completed, await worker.ProcessNextAsync("edge-worker", ct));
        }

        using var getAllInvalid = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{op.Id}", "tenant-a");
        var allInvalidOp = (await (await client.SendAsync(getAllInvalid, ct)).Content.ReadFromJsonAsync<OperationContract>(ct))!;
        Assert.Equal("succeeded", allInvalidOp.Status);
        Assert.Equal(0, allInvalidOp.Progress.AcceptedRows);
        Assert.Equal(1, allInvalidOp.Progress.RejectedRows);

        clock.Advance(TimeSpan.FromHours(25));
        using var errGone = CreateAuthedRequest(HttpMethod.Get, $"/api/operations/{op.Id}/errors", "tenant-a");
        Assert.Equal(HttpStatusCode.Gone, (await client.SendAsync(errGone, ct)).StatusCode);

        using var delGone = CreateAuthedRequest(HttpMethod.Delete, $"/api/operations/{op.Id}", "tenant-a");
        Assert.Equal(HttpStatusCode.Gone, (await client.SendAsync(delGone, ct)).StatusCode);
    }

    private static async Task<HttpResponseMessage> PostCsvAsync(
        HttpClient client,
        string tenantId,
        string idempotencyKey,
        string csvContent,
        CancellationToken ct)
    {
        using var multipart = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes(csvContent));
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        multipart.Add(fileContent, "file", "orders.csv");

        using var req = CreateAuthedRequest(HttpMethod.Post, "/api/imports", tenantId);
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        req.Content = multipart;
        return await client.SendAsync(req, ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateAuthedRequest(HttpMethod method, string uri, string tenantId)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        req.Headers.Add(TestAuthHandler.TenantHeader, tenantId);
        req.Headers.Add(TestAuthHandler.ScopeHeader, "orders.import");
        return req;
    }
}

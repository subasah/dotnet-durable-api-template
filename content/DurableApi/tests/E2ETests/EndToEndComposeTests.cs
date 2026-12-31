using System.Diagnostics;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace DurableApi.E2ETests;

public sealed class EndToEndComposeTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ComposeStack_SubmitMixed_KillAndRestartWorker_ReplayIdempotency_AndVerifyOtelTrace()
    {
        var ct = TestContext.Current.CancellationToken;
        var repoRoot = FindRepoRoot();
        var composeFile = Path.Combine(repoRoot, "compose.yaml");
        var projectName = $"e2e-{Guid.NewGuid():N}"[..20];

        var apiPort = GetFreeTcpPort();
        var workerHealthPort = GetFreeTcpPort();
        var postgresPort = GetFreeTcpPort();
        var otelGrpcPort = GetFreeTcpPort();
        var otelHttpPort = GetFreeTcpPort();

        await using var oidcHost = await EphemeralOidcServer.StartAsync(ct);

        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["API_PORT"] = apiPort.ToString(CultureInfo.InvariantCulture),
            ["WORKER_HEALTH_PORT"] = workerHealthPort.ToString(CultureInfo.InvariantCulture),
            ["POSTGRES_PORT"] = postgresPort.ToString(CultureInfo.InvariantCulture),
            ["OTEL_GRPC_PORT"] = otelGrpcPort.ToString(CultureInfo.InvariantCulture),
            ["OTEL_HTTP_PORT"] = otelHttpPort.ToString(CultureInfo.InvariantCulture),
            ["JWT_AUTHORITY"] = oidcHost.ContainerAuthority,
            ["JWT_AUDIENCE"] = "durable-api",
            ["JWT_REQUIRE_HTTPS"] = "false",
            ["WORKER_CHUNK_SIZE"] = "25",
            ["WORKER_LEASE_SECONDS"] = "5",
            ["WORKER_HEARTBEAT_SECONDS"] = "2",
            ["WORKER_PER_CHUNK_DELAY_MS"] = "150",
        };

        try
        {
            await RunComposeAsync(repoRoot, projectName, composeFile, env, "up -d --build", ct);

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{apiPort}") };
            using var workerHttp = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{workerHealthPort}") };

            await WaitForHealthyAsync(http, "/health/ready", TimeSpan.FromSeconds(120), ct);
            await WaitForHealthyAsync(workerHttp, "/health/ready", TimeSpan.FromSeconds(120), ct);

            var token = oidcHost.IssueToken("tenant-e2e", "orders.import");

            // 1. Submit mixed-row.csv and poll to completion.
            var mixedBytes = await File.ReadAllBytesAsync(Path.Combine(repoRoot, "samples", "csv", "mixed-row.csv"), ct);
            var submitResp = await PostCsvAsync(http, token, "e2e-mixed-0001", mixedBytes, ct);
            Assert.Equal(HttpStatusCode.Accepted, submitResp.StatusCode);
            var created = (await submitResp.Content.ReadFromJsonAsync<OperationDto>(JsonOptions, ct))!;

            var completed = await PollToTerminalAsync(http, token, created.Id, TimeSpan.FromSeconds(30), ct);
            Assert.Equal("succeeded", completed.Status);
            Assert.Equal(8, completed.Progress.ProcessedRows);
            Assert.Equal(2, completed.Progress.AcceptedRows);
            Assert.Equal(6, completed.Progress.RejectedRows);
            Assert.NotNull(completed.Result);

            using var errorsReq = CreateAuthedGet($"/api/operations/{created.Id}/errors?page=1&pageSize=20", token);
            var errorsResp = await http.SendAsync(errorsReq, ct);
            Assert.Equal(HttpStatusCode.OK, errorsResp.StatusCode);
            var errorsPage = (await errorsResp.Content.ReadFromJsonAsync<PagedErrorsDto>(JsonOptions, ct))!;
            Assert.Equal(6, errorsPage.TotalCount);
            Assert.Equal(6, errorsPage.Items.Count);

            // 2. Replay same Idempotency-Key -> same operation id.
            var replayResp = await PostCsvAsync(http, token, "e2e-mixed-0001", mixedBytes, ct);
            Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
            var replayed = (await replayResp.Content.ReadFromJsonAsync<OperationDto>(JsonOptions, ct))!;
            Assert.Equal(created.Id, replayed.Id);

            // 3. Submit 500-row CSV, kill worker mid-flight, start it again, assert single result.
            var largeCsv = BuildLargeValidCsv(500);
            var killSubmit = await PostCsvAsync(http, token, "e2e-kill-0001", largeCsv, ct);
            Assert.Equal(HttpStatusCode.Accepted, killSubmit.StatusCode);
            var killOp = (await killSubmit.Content.ReadFromJsonAsync<OperationDto>(JsonOptions, ct))!;

            await WaitForRunningWithProgressAsync(http, token, killOp.Id, TimeSpan.FromSeconds(30), ct);
            await RunComposeAsync(repoRoot, projectName, composeFile, env, "kill worker", ct);
            await Task.Delay(TimeSpan.FromSeconds(6), ct);
            await RunComposeAsync(repoRoot, projectName, composeFile, env, "start worker", ct);
            await WaitForHealthyAsync(workerHttp, "/health/ready", TimeSpan.FromSeconds(60), ct);

            var resumedDone = await PollToTerminalAsync(http, token, killOp.Id, TimeSpan.FromSeconds(60), ct);
            Assert.Equal("succeeded", resumedDone.Status);
            Assert.Equal(500, resumedDone.Progress.ProcessedRows);
            Assert.Equal(500, resumedDone.Progress.AcceptedRows);
            Assert.Equal(0, resumedDone.Progress.RejectedRows);
            Assert.NotNull(resumedDone.Result);

            // 4. Verify OTel collector received submit and linked worker processing spans.
            await VerifyOtelCorrelationAsync(repoRoot, projectName, composeFile, env, created.Id, ct);
        }
        finally
        {
            await SaveRedactedLogsAsync(repoRoot, projectName, composeFile, env);
            await RunComposeAsync(repoRoot, projectName, composeFile, env, "down -v --remove-orphans", CancellationToken.None);
        }
    }

    private static async Task VerifyOtelCorrelationAsync(
        string repoRoot,
        string projectName,
        string composeFile,
        Dictionary<string, string> env,
        Guid operationId,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var logs = await CaptureComposeAsync(repoRoot, projectName, composeFile, env, "logs --no-color otel-collector", ct);
            if (logs.Contains("import.submit", StringComparison.Ordinal)
                && logs.Contains("import.process", StringComparison.Ordinal)
                && logs.Contains("import.linked_traceparent", StringComparison.Ordinal)
                && logs.Contains(operationId.ToString(), StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }

        Assert.Fail("OpenTelemetry collector logs did not show correlated submit and linked process spans within timeout.");
    }

    private static async Task SaveRedactedLogsAsync(
        string repoRoot,
        string projectName,
        string composeFile,
        Dictionary<string, string> env)
    {
        try
        {
            var logs = await CaptureComposeAsync(repoRoot, projectName, composeFile, env, "logs --no-color", CancellationToken.None);
            var redacted = Regex.Replace(
                logs,
                @"Bearer\s+[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+\.[A-Za-z0-9\-_]+",
                "Bearer [REDACTED]",
                RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture,
                TimeSpan.FromSeconds(2));

            var outDir = Path.Combine(repoRoot, "tests", "E2ETests", "TestResults", "e2e-logs");
            Directory.CreateDirectory(outDir);
            await File.WriteAllTextAsync(Path.Combine(outDir, $"{projectName}.log"), redacted);
        }
        catch (Exception)
        {
            // Best effort log capture during teardown.
        }
    }

    private static async Task WaitForHealthyAsync(HttpClient client, string path, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                var resp = await client.GetAsync(new Uri(path, UriKind.Relative), ct);
                if (resp.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // Service not listening yet.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        }

        Assert.Fail($"Service at {client.BaseAddress}{path} did not become healthy within {timeout}.");
    }

    private static async Task WaitForRunningWithProgressAsync(
        HttpClient client,
        string token,
        Guid operationId,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var req = CreateAuthedGet($"/api/operations/{operationId}", token);
            var resp = await client.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.OK)
            {
                var op = (await resp.Content.ReadFromJsonAsync<OperationDto>(JsonOptions, ct))!;
                if (string.Equals(op.Status, "running", StringComparison.Ordinal) && op.Progress.ProcessedRows >= 25)
                {
                    return;
                }

                if (op.Status is "succeeded" or "failed" or "cancelled")
                {
                    Assert.Fail($"Operation completed before worker could be killed (status: {op.Status}).");
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        }

        Assert.Fail("Operation did not reach running with partial progress before timeout.");
    }

    private static async Task<OperationDto> PollToTerminalAsync(
        HttpClient client,
        string token,
        Guid operationId,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.Add(timeout);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var req = CreateAuthedGet($"/api/operations/{operationId}", token);
            var resp = await client.SendAsync(req, ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var op = (await resp.Content.ReadFromJsonAsync<OperationDto>(JsonOptions, ct))!;
            if (op.Status is "succeeded" or "failed" or "cancelled")
            {
                return op;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }

        Assert.Fail($"Operation {operationId} did not reach terminal status within {timeout}.");
        throw new InvalidOperationException();
    }

    private static async Task<HttpResponseMessage> PostCsvAsync(
        HttpClient client,
        string token,
        string idempotencyKey,
        byte[] csvBytes,
        CancellationToken ct)
    {
        using var multipart = new MultipartFormDataContent();
        var content = new ByteArrayContent(csvBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/csv");
        multipart.Add(content, "file", "import.csv");

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/imports");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Add("Idempotency-Key", idempotencyKey);
        req.Content = multipart;
        return await client.SendAsync(req, ct);
    }

    private static HttpRequestMessage CreateAuthedGet(string path, string token)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return req;
    }

    private static byte[] BuildLargeValidCsv(int rows)
    {
        var sb = new StringBuilder("sku,quantity,unit_price\n");
        for (var i = 1; i <= rows; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"SKU-E2E-{i:0000},{(i % 10) + 1},12.34\n");
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static async Task RunComposeAsync(
        string workingDir,
        string projectName,
        string composeFile,
        Dictionary<string, string> env,
        string subcommand,
        CancellationToken ct)
    {
        var psi = CreateComposePsi(workingDir, projectName, composeFile, env, subcommand);
        using var process = Process.Start(psi)!;
        var stdout = await process.StandardOutput.ReadToEndAsync(ct);
        var stderr = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker compose {subcommand} failed ({process.ExitCode}):\n{stdout}\n{stderr}");
        }
    }

    private static async Task<string> CaptureComposeAsync(
        string workingDir,
        string projectName,
        string composeFile,
        Dictionary<string, string> env,
        string subcommand,
        CancellationToken ct)
    {
        var psi = CreateComposePsi(workingDir, projectName, composeFile, env, subcommand);
        using var process = Process.Start(psi)!;
        var stdout = await process.StandardOutput.ReadToEndAsync(ct);
        var stderr = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        return stdout + "\n" + stderr;
    }

    private static ProcessStartInfo CreateComposePsi(
        string workingDir,
        string projectName,
        string composeFile,
        Dictionary<string, string> env,
        string subcommand)
    {
        var psi = new ProcessStartInfo("docker", $"compose -p {projectName} -f \"{composeFile}\" {subcommand}")
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var kv in env)
        {
            psi.Environment[kv.Key] = kv.Value;
        }

        return psi;
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "compose.yaml")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate compose.yaml from test base directory.");
    }

    private sealed record OperationProgressDto(int ProcessedRows, int AcceptedRows, int RejectedRows);
    private sealed record OperationResultDto(Guid ResultId, int AcceptedRows, int RejectedRows);
    private sealed record OperationDto(Guid Id, string Status, int Version, OperationProgressDto Progress, OperationResultDto? Result);
    private sealed record RowErrorDto(int RowNumber, string Code, string Message);
    private sealed record PagedErrorsDto(IReadOnlyList<RowErrorDto> Items, int Page, int PageSize, int TotalCount);

    private sealed class EphemeralOidcServer : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly RSA _rsa;
        private readonly RsaSecurityKey _securityKey;
        private readonly string _kid;

        private EphemeralOidcServer(WebApplication app, RSA rsa, RsaSecurityKey securityKey, string kid, int port)
        {
            _app = app;
            _rsa = rsa;
            _securityKey = securityKey;
            _kid = kid;
            ContainerAuthority = $"http://host.docker.internal:{port}";
        }

        public string ContainerAuthority { get; }

        public static async Task<EphemeralOidcServer> StartAsync(CancellationToken ct)
        {
            var port = GetFreeTcpPort();
            var rsa = RSA.Create(2048);
            var kid = Guid.NewGuid().ToString("N");
            var securityKey = new RsaSecurityKey(rsa) { KeyId = kid };
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(securityKey);
            jwk.Use = "sig";
            jwk.Alg = SecurityAlgorithms.RsaSha256;

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.ListenAnyIP(port));
            var app = builder.Build();

            var authority = $"http://host.docker.internal:{port}";
            app.MapGet("/.well-known/openid-configuration", () => Results.Json(new
            {
                issuer = authority,
                jwks_uri = $"{authority}/jwks.json",
            }));

            app.MapGet("/jwks.json", () => Results.Json(new
            {
                keys = new[]
                {
                    new
                    {
                        kty = jwk.Kty,
                        use = jwk.Use,
                        kid = jwk.Kid,
                        alg = jwk.Alg,
                        n = jwk.N,
                        e = jwk.E,
                    },
                },
            }));

            await app.StartAsync(ct);
            return new EphemeralOidcServer(app, rsa, securityKey, kid, port);
        }

        public string IssueToken(string tenantId, string scope)
        {
            var creds = new SigningCredentials(_securityKey, SecurityAlgorithms.RsaSha256);
            var handler = new JwtSecurityTokenHandler();
            var token = new JwtSecurityToken(
                issuer: ContainerAuthority,
                audience: "durable-api",
                claims:
                [
                    new Claim("tenant_id", tenantId),
                    new Claim("scope", scope),
                    new Claim("sub", "e2e-runner"),
                ],
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(30),
                signingCredentials: creds);
            token.Header["kid"] = _kid;
            return handler.WriteToken(token);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            _rsa.Dispose();
        }
    }
}

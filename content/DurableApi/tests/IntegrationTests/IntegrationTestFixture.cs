using System.Security.Claims;
using System.Text.Encodings.Web;
using DurableApi.Api.Endpoints;
using DurableApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Respawn;
using Testcontainers.PostgreSql;
using Xunit;

namespace DurableApi.IntegrationTests;

public sealed class IntegrationTestFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("durableapi_test")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    private Respawner? _respawner;

    public string ConnectionString => _postgres.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync().ConfigureAwait(false);

        var options = new DbContextOptionsBuilder<ImportDbContext>()
            .UseNpgsql(ConnectionString)
            .Options;

        await using var db = new ImportDbContext(options);
        await db.Database.MigrateAsync().ConfigureAwait(false);

        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync().ConfigureAwait(false);
        _respawner = await Respawner.CreateAsync(conn, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            SchemasToInclude = ["public"],
            TablesToIgnore = ["__EFMigrationsHistory"],
        }).ConfigureAwait(false);
    }

    public async Task ResetDatabaseAsync()
    {
        if (_respawner is null)
        {
            return;
        }

        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync().ConfigureAwait(false);
        await _respawner.ResetAsync(conn).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _postgres.DisposeAsync().ConfigureAwait(false);
    }

    public ImportApiWebApplicationFactory CreateApiFactory(
        TestClock? clock = null,
        Action<IServiceCollection>? configureServices = null) =>
        new(ConnectionString, clock ?? new TestClock(), configureServices);
}

[CollectionDefinition("Postgres")]
public sealed class PostgresCollection : ICollectionFixture<IntegrationTestFixture>;

public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _utcNow = new(2026, 2, 1, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
}

public sealed class ImportApiWebApplicationFactory : WebApplicationFactory<DurableApi.Api.Program>
{
    private readonly string _connectionString;
    private readonly TestClock _clock;
    private readonly Action<IServiceCollection>? _configureServices;

    public ImportApiWebApplicationFactory(
        string connectionString,
        TestClock clock,
        Action<IServiceCollection>? configureServices = null)
    {
        _connectionString = connectionString;
        _clock = clock;
        _configureServices = configureServices;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres", _connectionString);
        builder.UseSetting("Retention:CompletedHours", "24");
        builder.UseSetting("Retention:TombstoneHours", "24");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(_clock);

            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

            _configureServices?.Invoke(services);
        });
    }
}

internal sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "TestBearer";
    public const string TenantHeader = "X-Test-Tenant";
    public const string ScopeHeader = "X-Test-Scope";

    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var authHeader)
            || !authHeader.ToString().StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var token = authHeader.ToString()["Bearer ".Length..].Trim();
        if (string.Equals(token, "invalid", StringComparison.Ordinal))
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid test token."));
        }

        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "test-user") };
        if (Request.Headers.TryGetValue(TenantHeader, out var tenant) && !string.IsNullOrWhiteSpace(tenant))
        {
            claims.Add(new Claim(ImportEndpoints.TenantIdClaimType, tenant.ToString()));
        }

        if (Request.Headers.TryGetValue(ScopeHeader, out var scope) && !string.IsNullOrWhiteSpace(scope))
        {
            claims.Add(new Claim("scope", scope.ToString()));
        }

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}

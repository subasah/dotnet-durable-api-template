using System.Text.Json;
using DurableApi.Api.Endpoints;
using DurableApi.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.AddOpenApi();
builder.Services.AddImportInfrastructure(builder.Configuration);
builder.Services.AddImportTelemetry(builder.Configuration, "DurableApi.Api", instrumentAspNetCore: true);

var jwtSection = builder.Configuration.GetSection("Authentication:Jwt");
var authority = jwtSection["Authority"] ?? builder.Configuration["JWT_AUTHORITY"];
var audience = jwtSection["Audience"] ?? builder.Configuration["JWT_AUDIENCE"];
var requireHttpsMetadata = jwtSection.GetValue("RequireHttpsMetadata", !builder.Environment.IsDevelopment());

if (builder.Environment.IsProduction()
    && (string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience)))
{
    throw new InvalidOperationException(
        "Production JWT authentication requires Authentication:Jwt:Authority (or JWT_AUTHORITY) and Authentication:Jwt:Audience (or JWT_AUDIENCE).");
}

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        if (!string.IsNullOrWhiteSpace(authority))
        {
            options.Authority = authority;
        }

        if (!string.IsNullOrWhiteSpace(audience))
        {
            options.Audience = audience;
        }

        options.RequireHttpsMetadata = requireHttpsMetadata;
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var principal = context.Principal;
                if (principal is null
                    || string.IsNullOrWhiteSpace(principal.FindFirst(ImportEndpoints.TenantIdClaimType)?.Value)
                    || !ImportEndpoints.HasRequiredScope(principal, ImportEndpoints.RequiredScope))
                {
                    context.Fail("Token must include a non-empty tenant_id claim and orders.import scope.");
                }

                return Task.CompletedTask;
            },
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

app.UseExceptionHandler();

if (app.Environment.IsDevelopment() || app.Configuration.GetValue("OpenApi:Enabled", false))
{
    app.MapOpenApi();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
});

app.MapImportEndpoints();

await app.RunAsync().ConfigureAwait(false);

namespace DurableApi.Api
{
    public partial class Program;
}

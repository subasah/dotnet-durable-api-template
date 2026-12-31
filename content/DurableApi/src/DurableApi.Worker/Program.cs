using DurableApi.Infrastructure;
using DurableApi.Worker;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddImportInfrastructure(builder.Configuration);
builder.Services.AddImportTelemetry(builder.Configuration, "DurableApi.Worker", instrumentAspNetCore: false);
builder.Services.AddHostedService<ImportWorkerService>();

var app = builder.Build();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
});

await app.RunAsync().ConfigureAwait(false);

namespace DurableApi.Worker
{
    public partial class Program;
}

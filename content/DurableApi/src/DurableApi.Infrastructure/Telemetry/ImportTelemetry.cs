using System.Diagnostics;
using System.Diagnostics.Metrics;
using DurableApi.Application.Imports;

namespace DurableApi.Infrastructure.Telemetry;

public static class TelemetryNames
{
    public const string ActivitySourceName = "DurableApi";
    public const string MeterName = "DurableApi";
}

internal sealed class ImportTelemetry : IImportTelemetry
{
    private static readonly ActivitySource Source = new(TelemetryNames.ActivitySourceName);
    private static readonly Meter Meter = new(TelemetryNames.MeterName);

    private static readonly Counter<long> SubmittedCounter = Meter.CreateCounter<long>("durable_api.imports.submitted");
    private static readonly Counter<long> ClaimedCounter = Meter.CreateCounter<long>("durable_api.imports.claimed");
    private static readonly Counter<long> RowFailureCounter = Meter.CreateCounter<long>("durable_api.imports.row_failures");
    private static readonly Counter<long> CompletedCounter = Meter.CreateCounter<long>("durable_api.imports.completed");
    private static readonly Counter<long> CancelledCounter = Meter.CreateCounter<long>("durable_api.imports.cancelled");

    public IDisposable? StartSubmitActivity(Guid? operationId, string tenantId)
    {
        var activity = Source.StartActivity("import.submit", ActivityKind.Internal);
        if (activity is not null)
        {
            activity.SetTag("tenant.id", tenantId);
            if (operationId.HasValue)
            {
                activity.SetTag("operation.id", operationId.Value.ToString());
            }
        }

        return activity;
    }

    public IDisposable? StartClaimActivity(string workerId)
    {
        var activity = Source.StartActivity("import.claim", ActivityKind.Internal);
        activity?.SetTag("worker.id", workerId);
        return activity;
    }

    public IDisposable? StartProcessActivity(Guid operationId, string tenantId, string? traceParent)
    {
        ActivityLink[]? links = null;
        if (!string.IsNullOrWhiteSpace(traceParent)
            && ActivityContext.TryParse(traceParent, null, isRemote: true, out var linkedContext))
        {
            links = [new ActivityLink(linkedContext)];
        }

        var activity = Source.StartActivity(
            "import.process",
            ActivityKind.Consumer,
            parentContext: default,
            links: links);

        if (activity is not null)
        {
            activity.SetTag("operation.id", operationId.ToString());
            activity.SetTag("tenant.id", tenantId);
            if (!string.IsNullOrWhiteSpace(traceParent))
            {
                activity.SetTag("import.linked_traceparent", traceParent);
            }
        }

        return activity;
    }

    public void RecordSubmitted(string tenantId) =>
        SubmittedCounter.Add(1, new KeyValuePair<string, object?>("tenant.id", tenantId));

    public void RecordClaimed(string workerId) =>
        ClaimedCounter.Add(1, new KeyValuePair<string, object?>("worker.id", workerId));

    public void RecordRowFailure(string errorCode) =>
        RowFailureCounter.Add(1, new KeyValuePair<string, object?>("error.code", errorCode));

    public void RecordCompleted(string outcome) =>
        CompletedCounter.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    public void RecordCancelled() => CancelledCounter.Add(1);
}

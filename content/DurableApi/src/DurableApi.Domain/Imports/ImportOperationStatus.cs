namespace DurableApi.Domain.Imports;

public enum ImportOperationStatus
{
    Queued = 0,
    Running = 1,
    CancelRequested = 2,
    Succeeded = 3,
    Failed = 4,
    Cancelled = 5,
}

public static class ImportOperationStatusExtensions
{
    public static bool IsTerminal(this ImportOperationStatus status) =>
        status is ImportOperationStatus.Succeeded
            or ImportOperationStatus.Failed
            or ImportOperationStatus.Cancelled;

    public static string ToWireString(this ImportOperationStatus status) =>
        status switch
        {
            ImportOperationStatus.Queued => "queued",
            ImportOperationStatus.Running => "running",
            ImportOperationStatus.CancelRequested => "cancel_requested",
            ImportOperationStatus.Succeeded => "succeeded",
            ImportOperationStatus.Failed => "failed",
            ImportOperationStatus.Cancelled => "cancelled",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown operation status."),
        };

    public static ImportOperationStatus ParseWireString(string value) =>
        value switch
        {
            "queued" => ImportOperationStatus.Queued,
            "running" => ImportOperationStatus.Running,
            "cancel_requested" => ImportOperationStatus.CancelRequested,
            "succeeded" => ImportOperationStatus.Succeeded,
            "failed" => ImportOperationStatus.Failed,
            "cancelled" => ImportOperationStatus.Cancelled,
            _ => throw new ArgumentException($"Unknown operation status '{value}'.", nameof(value)),
        };
}

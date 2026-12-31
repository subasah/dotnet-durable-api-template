using DurableApi.Domain.Imports;

namespace DurableApi.Application.Imports;

public interface IImportRepository
{
    Task<SubmitImportPersistenceResult> CreateOrGetByIdempotencyKeyAsync(
        ImportOperation operation,
        byte[] payloadBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ImportOperation?> GetOperationAsync(
        string tenantId,
        Guid operationId,
        CancellationToken cancellationToken);

    Task<PagedRowErrorsContract> GetRowErrorsAsync(
        string tenantId,
        Guid operationId,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<ImportOperation?> RequestCancellationAsync(
        string tenantId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

public sealed record SubmitImportPersistenceResult(
    bool Created,
    bool IdempotencyConflict,
    ImportOperation Operation);

public interface IWorkerWorkRepository
{
    Task<ClaimedWork?> ClaimNextWorkAsync(
        string workerId,
        TimeSpan leaseDuration,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<bool> HeartbeatLeaseAsync(
        Guid operationId,
        long leaseGeneration,
        string workerId,
        TimeSpan leaseDuration,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ChunkCommitOutcome> CommitRowChunkAsync(
        Guid operationId,
        string tenantId,
        long leaseGeneration,
        IReadOnlyList<ValidatedOrderLine> acceptedLines,
        IReadOnlyList<ImportRowErrorRecord> rowErrors,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<bool> CompleteOperationAsync(
        Guid operationId,
        long leaseGeneration,
        Guid resultId,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow,
        CancellationToken cancellationToken);

    Task<bool> MarkCancelledAsync(
        Guid operationId,
        long leaseGeneration,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow,
        CancellationToken cancellationToken);

    Task<bool> MarkFailedAsync(
        Guid operationId,
        long leaseGeneration,
        string errorCode,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow,
        CancellationToken cancellationToken);
}

public interface IImportTelemetry
{
    IDisposable? StartSubmitActivity(Guid? operationId, string tenantId);
    IDisposable? StartClaimActivity(string workerId);
    IDisposable? StartProcessActivity(Guid operationId, string tenantId, string? traceParent);

    void RecordSubmitted(string tenantId);
    void RecordClaimed(string workerId);
    void RecordRowFailure(string errorCode);
    void RecordCompleted(string outcome);
    void RecordCancelled();
}

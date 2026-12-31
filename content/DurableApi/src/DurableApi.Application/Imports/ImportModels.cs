using DurableApi.Domain.Imports;

namespace DurableApi.Application.Imports;

public sealed record ImportRetentionSettings
{
    public TimeSpan RetentionWindow { get; init; } = TimeSpan.FromDays(7);
    public TimeSpan TombstoneWindow { get; init; } = TimeSpan.FromDays(7);
}

public sealed record SubmitImportCommand(
    string TenantId,
    string? IdempotencyKeyHeader,
    string FileName,
    byte[] FileBytes,
    string? TraceParent);

public enum SubmitImportOutcome
{
    Created = 0,
    Replayed = 1,
    IdempotencyConflict = 2,
    ValidationFailed = 3,
}

public sealed record SubmitImportResult(
    SubmitImportOutcome Outcome,
    OperationContract? Operation,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record GetOperationResult(
    OperationLookupOutcome Outcome,
    OperationContract? Operation);

public sealed record GetOperationErrorsResult(
    OperationLookupOutcome Outcome,
    PagedRowErrorsContract? Errors);

public enum OperationLookupOutcome
{
    Found = 0,
    NotFound = 1,
    ExpiredTombstone = 2,
}

public sealed record ClaimedWork(
    ImportOperation Operation,
    long LeaseGeneration,
    byte[] PayloadBytes);

public enum ChunkCommitOutcome
{
    Committed = 0,
    CancelRequested = 1,
    LeaseLost = 2,
}

public sealed record ImportRowErrorRecord(
    int RowNumber,
    string Code,
    string Message);

public sealed record WorkProcessingSettings
{
    public int ChunkSize { get; init; } = 100;
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(4);
    public int PerChunkDelayMs { get; init; }
}

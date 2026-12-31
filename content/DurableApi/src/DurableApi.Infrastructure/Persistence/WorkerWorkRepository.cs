using System.Data;
using DurableApi.Application.Imports;
using DurableApi.Domain.Imports;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DurableApi.Infrastructure.Persistence;

internal sealed partial class WorkerWorkRepository : IWorkerWorkRepository
{
    private readonly ImportDbContext _dbContext;

    public WorkerWorkRepository(ImportDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<ClaimedWork?> ClaimNextWorkAsync(
        string workerId,
        TimeSpan leaseDuration,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        await using var _ = transaction.ConfigureAwait(false);

        var connection = (NpgsqlConnection)_dbContext.Database.GetDbConnection();
        var operationId = await SelectNextClaimableOperationIdAsync(connection, now, cancellationToken).ConfigureAwait(false);
        if (!operationId.HasValue)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var leaseGeneration = await AcquireLeaseAsync(connection, operationId.Value, workerId, now.Add(leaseDuration), now, cancellationToken)
            .ConfigureAwait(false);

        var opEntity = await _dbContext.ImportOperations
            .SingleAsync(x => x.Id == operationId.Value, cancellationToken)
            .ConfigureAwait(false);

        var domainOp = ImportRepository.MapToDomain(opEntity);
        domainOp.StartOrResume(now);

        opEntity.Status = domainOp.Status.ToWireString();
        opEntity.Version = domainOp.Version;
        opEntity.UpdatedAt = domainOp.UpdatedAt;
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var payloadBytes = await _dbContext.ImportPayloads
            .AsNoTracking()
            .Where(x => x.OperationId == operationId.Value)
            .Select(x => x.Content)
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ClaimedWork(domainOp, leaseGeneration, payloadBytes);
    }

    public async Task<bool> HeartbeatLeaseAsync(
        Guid operationId,
        long leaseGeneration,
        string workerId,
        TimeSpan leaseDuration,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var leaseExpiresAt = now.Add(leaseDuration);
        var affected = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE import_work_items
            SET lease_expires_at = {leaseExpiresAt}, updated_at = {now}
            WHERE operation_id = {operationId}
              AND lease_generation = {leaseGeneration}
              AND lease_owner = {workerId}
              AND state = 'leased'
            """,
            cancellationToken).ConfigureAwait(false);

        return affected == 1;
    }

    public async Task<ChunkCommitOutcome> CommitRowChunkAsync(
        Guid operationId,
        string tenantId,
        long leaseGeneration,
        IReadOnlyList<ValidatedOrderLine> acceptedLines,
        IReadOnlyList<ImportRowErrorRecord> rowErrors,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        await using var _ = transaction.ConfigureAwait(false);

        var connection = (NpgsqlConnection)_dbContext.Database.GetDbConnection();
        if (!await VerifyAndLockLeaseAsync(connection, operationId, leaseGeneration, now, cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return ChunkCommitOutcome.LeaseLost;
        }

        var statusCheck = await CheckOperationActiveForCommitAsync(connection, operationId, cancellationToken).ConfigureAwait(false);
        if (statusCheck != ChunkCommitOutcome.Committed)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return statusCheck;
        }

        if (acceptedLines.Count > 0)
        {
            await InsertAcceptedLinesIdempotentlyAsync(connection, operationId, tenantId, acceptedLines, now, cancellationToken)
                .ConfigureAwait(false);
        }

        if (rowErrors.Count > 0)
        {
            await InsertRowErrorsIdempotentlyAsync(connection, operationId, tenantId, rowErrors, now, cancellationToken)
                .ConfigureAwait(false);
        }

        await UpdateOperationCountersAsync(connection, operationId, processedRows, acceptedRows, rejectedRows, now, cancellationToken)
            .ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ChunkCommitOutcome.Committed;
    }

    public async Task<bool> CompleteOperationAsync(
        Guid operationId,
        long leaseGeneration,
        Guid resultId,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        await using var _ = transaction.ConfigureAwait(false);

        if (!await CompleteWorkLeaseAsync(operationId, leaseGeneration, now, cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        var expiresAt = now.Add(retentionWindow);
        var tombstoneUntil = expiresAt.Add(tombstoneWindow);

        var opAffected = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE import_operations
            SET status = 'succeeded',
                result_id = {resultId},
                error_code = NULL,
                processed_rows = {processedRows},
                accepted_rows = {acceptedRows},
                rejected_rows = {rejectedRows},
                version = version + 1,
                updated_at = {now},
                completed_at = {now},
                expires_at = {expiresAt},
                tombstone_until = {tombstoneUntil}
            WHERE id = {operationId}
              AND status IN ('queued', 'running')
            """,
            cancellationToken).ConfigureAwait(false);

        if (opAffected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> MarkCancelledAsync(
        Guid operationId,
        long leaseGeneration,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        await using var _ = transaction.ConfigureAwait(false);

        if (!await CompleteWorkLeaseAsync(operationId, leaseGeneration, now, cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        var expiresAt = now.Add(retentionWindow);
        var tombstoneUntil = expiresAt.Add(tombstoneWindow);

        var opAffected = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE import_operations
            SET status = 'cancelled',
                processed_rows = {processedRows},
                accepted_rows = {acceptedRows},
                rejected_rows = {rejectedRows},
                version = version + 1,
                updated_at = {now},
                completed_at = {now},
                expires_at = {expiresAt},
                tombstone_until = {tombstoneUntil}
            WHERE id = {operationId}
              AND status IN ('queued', 'running', 'cancel_requested')
            """,
            cancellationToken).ConfigureAwait(false);

        if (opAffected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> MarkFailedAsync(
        Guid operationId,
        long leaseGeneration,
        string errorCode,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        await using var _ = transaction.ConfigureAwait(false);

        if (!await CompleteWorkLeaseAsync(operationId, leaseGeneration, now, cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        var expiresAt = now.Add(retentionWindow);
        var tombstoneUntil = expiresAt.Add(tombstoneWindow);

        var opAffected = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE import_operations
            SET status = 'failed',
                result_id = NULL,
                error_code = {errorCode},
                version = version + 1,
                updated_at = {now},
                completed_at = {now},
                expires_at = {expiresAt},
                tombstone_until = {tombstoneUntil}
            WHERE id = {operationId}
              AND status IN ('queued', 'running', 'cancel_requested')
            """,
            cancellationToken).ConfigureAwait(false);

        if (opAffected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> CompleteWorkLeaseAsync(
        Guid operationId,
        long leaseGeneration,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var affected = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE import_work_items
            SET state = 'completed', lease_expires_at = NULL, updated_at = {now}
            WHERE operation_id = {operationId}
              AND lease_generation = {leaseGeneration}
              AND state = 'leased'
            """,
            cancellationToken).ConfigureAwait(false);

        return affected == 1;
    }
}

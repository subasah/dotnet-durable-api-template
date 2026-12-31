using System.Data;
using DurableApi.Application.Imports;
using DurableApi.Domain.Imports;
using DurableApi.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DurableApi.Infrastructure.Persistence;

internal sealed class ImportRepository : IImportRepository
{
    private readonly ImportDbContext _dbContext;

    public ImportRepository(ImportDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<SubmitImportPersistenceResult> CreateOrGetByIdempotencyKeyAsync(
        ImportOperation operation,
        byte[] payloadBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        await using var _ = transaction.ConfigureAwait(false);

        var connection = (NpgsqlConnection)_dbContext.Database.GetDbConnection();
        var inserted = await TryInsertOperationRowAsync(connection, operation, cancellationToken).ConfigureAwait(false);

        if (inserted)
        {
            await InsertPayloadAndWorkItemAsync(operation, payloadBytes, now, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SubmitImportPersistenceResult(true, false, operation);
        }

        var existingEntity = await _dbContext.ImportOperations
            .AsNoTracking()
            .SingleAsync(
                x => x.TenantId == operation.TenantId && x.IdempotencyKey == operation.IdempotencyKey,
                cancellationToken)
            .ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var existingDomain = MapToDomain(existingEntity);
        var comparison = existingDomain.ComparePayloadHash(operation.PayloadSha256);
        return new SubmitImportPersistenceResult(
            false,
            comparison == IdempotencyComparison.Conflict,
            existingDomain);
    }

    public async Task<ImportOperation?> GetOperationAsync(
        string tenantId,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var entity = await _dbContext.ImportOperations
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == operationId && x.TenantId == tenantId, cancellationToken)
            .ConfigureAwait(false);

        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<PagedRowErrorsContract> GetRowErrorsAsync(
        string tenantId,
        Guid operationId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = _dbContext.ImportRowErrors
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OperationId == operationId);

        var totalCount = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await query
            .OrderBy(x => x.RowNumber)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new ImportRowErrorContract(x.RowNumber, x.Code, x.Message))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new PagedRowErrorsContract(items, page, pageSize, totalCount);
    }

    public async Task<ImportOperation?> RequestCancellationAsync(
        string tenantId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);
        await using var _ = transaction.ConfigureAwait(false);

        var entity = await _dbContext.ImportOperations
            .FromSqlInterpolated(
                $"SELECT * FROM import_operations WHERE id = {operationId} AND tenant_id = {tenantId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var domain = MapToDomain(entity);
        if (domain.RequestCancellation(now))
        {
            entity.Status = domain.Status.ToWireString();
            entity.Version = domain.Version;
            entity.UpdatedAt = domain.UpdatedAt;
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return domain;
    }

    private static async Task<bool> TryInsertOperationRowAsync(
        NpgsqlConnection connection,
        ImportOperation operation,
        CancellationToken cancellationToken)
    {
        using var insertCmd = connection.CreateCommand();
        insertCmd.CommandText = """
            INSERT INTO import_operations (
                id, tenant_id, idempotency_key, payload_sha256, original_file_name,
                byte_length, declared_row_count, status, version,
                processed_rows, accepted_rows, rejected_rows,
                result_id, error_code, trace_parent, checksum_algorithm,
                created_at, updated_at, completed_at, expires_at, tombstone_until
            )
            VALUES (
                @id, @tenant_id, @idempotency_key, @payload_sha256, @original_file_name,
                @byte_length, @declared_row_count, @status, @version,
                @processed_rows, @accepted_rows, @rejected_rows,
                @result_id, @error_code, @trace_parent, @checksum_algorithm,
                @created_at, @updated_at, @completed_at, @expires_at, @tombstone_until
            )
            ON CONFLICT (tenant_id, idempotency_key) DO NOTHING
            RETURNING id;
            """;

        insertCmd.Parameters.AddWithValue("id", operation.Id);
        insertCmd.Parameters.AddWithValue("tenant_id", operation.TenantId);
        insertCmd.Parameters.AddWithValue("idempotency_key", operation.IdempotencyKey);
        insertCmd.Parameters.AddWithValue("payload_sha256", operation.PayloadSha256);
        insertCmd.Parameters.AddWithValue("original_file_name", operation.OriginalFileName);
        insertCmd.Parameters.AddWithValue("byte_length", operation.ByteLength);
        insertCmd.Parameters.AddWithValue("declared_row_count", operation.DeclaredRowCount);
        insertCmd.Parameters.AddWithValue("status", operation.Status.ToWireString());
        insertCmd.Parameters.AddWithValue("version", operation.Version);
        insertCmd.Parameters.AddWithValue("processed_rows", operation.ProcessedRows);
        insertCmd.Parameters.AddWithValue("accepted_rows", operation.AcceptedRows);
        insertCmd.Parameters.AddWithValue("rejected_rows", operation.RejectedRows);
        insertCmd.Parameters.AddWithValue("result_id", (object?)operation.ResultId ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("error_code", (object?)operation.ErrorCode ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("trace_parent", (object?)operation.TraceParent ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("checksum_algorithm", "sha256");
        insertCmd.Parameters.AddWithValue("created_at", operation.CreatedAt);
        insertCmd.Parameters.AddWithValue("updated_at", operation.UpdatedAt);
        insertCmd.Parameters.AddWithValue("completed_at", (object?)operation.CompletedAt ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("expires_at", (object?)operation.ExpiresAt ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue("tombstone_until", (object?)operation.TombstoneUntil ?? DBNull.Value);

        var insertedId = await insertCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return insertedId is not null && insertedId != DBNull.Value;
    }

    private async Task InsertPayloadAndWorkItemAsync(
        ImportOperation operation,
        byte[] payloadBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        _dbContext.ImportPayloads.Add(new ImportPayloadEntity
        {
            OperationId = operation.Id,
            TenantId = operation.TenantId,
            Content = payloadBytes,
            Sha256 = operation.PayloadSha256,
            CreatedAt = now,
        });

        _dbContext.ImportWorkItems.Add(new ImportWorkItemEntity
        {
            OperationId = operation.Id,
            TenantId = operation.TenantId,
            State = "pending",
            LeaseOwner = null,
            LeaseExpiresAt = null,
            LeaseGeneration = 0,
            RetryCount = 0,
            AvailableAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        });

        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static ImportOperation MapToDomain(ImportOperationEntity entity) =>
        ImportOperation.Rehydrate(
            entity.Id,
            entity.TenantId,
            entity.IdempotencyKey,
            entity.PayloadSha256,
            entity.OriginalFileName,
            entity.ByteLength,
            entity.DeclaredRowCount,
            ImportOperationStatusExtensions.ParseWireString(entity.Status),
            entity.Version,
            entity.ProcessedRows,
            entity.AcceptedRows,
            entity.RejectedRows,
            entity.ResultId,
            entity.ErrorCode,
            entity.TraceParent,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.CompletedAt,
            entity.ExpiresAt,
            entity.TombstoneUntil);
}

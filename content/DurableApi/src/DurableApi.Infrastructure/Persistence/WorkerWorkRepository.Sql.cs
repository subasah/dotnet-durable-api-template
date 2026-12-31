using System.Globalization;
using DurableApi.Application.Imports;
using DurableApi.Domain.Imports;
using Npgsql;

namespace DurableApi.Infrastructure.Persistence;

internal sealed partial class WorkerWorkRepository
{
    private static async Task<Guid?> SelectNextClaimableOperationIdAsync(
        NpgsqlConnection connection,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var selectCmd = connection.CreateCommand();
        selectCmd.CommandText = """
            SELECT wi.operation_id
            FROM import_work_items wi
            INNER JOIN import_operations op ON op.id = wi.operation_id
            WHERE wi.state IN ('pending', 'leased')
              AND (wi.state = 'pending' OR wi.lease_expires_at <= @now)
              AND wi.available_at <= @now
              AND op.status IN ('queued', 'running', 'cancel_requested')
            ORDER BY wi.available_at ASC, wi.created_at ASC
            FOR UPDATE OF wi SKIP LOCKED
            LIMIT 1;
            """;
        selectCmd.Parameters.AddWithValue("now", now);

        var scalar = await selectCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return scalar is Guid foundId ? foundId : null;
    }

    private static async Task<long> AcquireLeaseAsync(
        NpgsqlConnection connection,
        Guid operationId,
        string workerId,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var claimCmd = connection.CreateCommand();
        claimCmd.CommandText = """
            UPDATE import_work_items
            SET retry_count = CASE WHEN state = 'leased' THEN retry_count + 1 ELSE retry_count END,
                state = 'leased',
                lease_owner = @worker_id,
                lease_expires_at = @lease_expires_at,
                lease_generation = lease_generation + 1,
                updated_at = @now
            WHERE operation_id = @operation_id
            RETURNING lease_generation;
            """;
        claimCmd.Parameters.AddWithValue("worker_id", workerId);
        claimCmd.Parameters.AddWithValue("lease_expires_at", leaseExpiresAt);
        claimCmd.Parameters.AddWithValue("now", now);
        claimCmd.Parameters.AddWithValue("operation_id", operationId);

        var genScalar = await claimCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(genScalar, CultureInfo.InvariantCulture);
    }

    private static async Task<bool> VerifyAndLockLeaseAsync(
        NpgsqlConnection connection,
        Guid operationId,
        long leaseGeneration,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var lockWorkCmd = connection.CreateCommand();
        lockWorkCmd.CommandText = """
            UPDATE import_work_items
            SET updated_at = @now
            WHERE operation_id = @operation_id
              AND lease_generation = @lease_generation
              AND state = 'leased'
            RETURNING operation_id;
            """;
        lockWorkCmd.Parameters.AddWithValue("now", now);
        lockWorkCmd.Parameters.AddWithValue("operation_id", operationId);
        lockWorkCmd.Parameters.AddWithValue("lease_generation", leaseGeneration);

        var locked = await lockWorkCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return locked is not null && locked != DBNull.Value;
    }

    private static async Task<ChunkCommitOutcome> CheckOperationActiveForCommitAsync(
        NpgsqlConnection connection,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        using var statusCmd = connection.CreateCommand();
        statusCmd.CommandText = """
            SELECT status
            FROM import_operations
            WHERE id = @operation_id
            FOR UPDATE;
            """;
        statusCmd.Parameters.AddWithValue("operation_id", operationId);
        var currentStatus = (string?)await statusCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        if (string.Equals(currentStatus, "cancel_requested", StringComparison.Ordinal))
        {
            return ChunkCommitOutcome.CancelRequested;
        }

        return string.Equals(currentStatus, "running", StringComparison.Ordinal)
            || string.Equals(currentStatus, "queued", StringComparison.Ordinal)
            ? ChunkCommitOutcome.Committed
            : ChunkCommitOutcome.LeaseLost;
    }

    private static async Task UpdateOperationCountersAsync(
        NpgsqlConnection connection,
        Guid operationId,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var updateOpCmd = connection.CreateCommand();
        updateOpCmd.CommandText = """
            UPDATE import_operations
            SET processed_rows = @processed_rows,
                accepted_rows = @accepted_rows,
                rejected_rows = @rejected_rows,
                version = version + 1,
                updated_at = @now
            WHERE id = @operation_id;
            """;
        updateOpCmd.Parameters.AddWithValue("processed_rows", processedRows);
        updateOpCmd.Parameters.AddWithValue("accepted_rows", acceptedRows);
        updateOpCmd.Parameters.AddWithValue("rejected_rows", rejectedRows);
        updateOpCmd.Parameters.AddWithValue("now", now);
        updateOpCmd.Parameters.AddWithValue("operation_id", operationId);
        await updateOpCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertAcceptedLinesIdempotentlyAsync(
        NpgsqlConnection connection,
        Guid operationId,
        string tenantId,
        IReadOnlyList<ValidatedOrderLine> lines,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var count = lines.Count;
        var ids = new Guid[count];
        var tenants = new string[count];
        var opIds = new Guid[count];
        var rows = new int[count];
        var skus = new string[count];
        var quantities = new int[count];
        var prices = new decimal[count];
        var createdAts = new DateTimeOffset[count];

        for (var i = 0; i < count; i++)
        {
            ids[i] = Guid.NewGuid();
            tenants[i] = tenantId;
            opIds[i] = operationId;
            rows[i] = lines[i].RowNumber;
            skus[i] = lines[i].Sku;
            quantities[i] = lines[i].Quantity;
            prices[i] = lines[i].UnitPrice;
            createdAts[i] = now;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO accepted_order_lines (id, tenant_id, operation_id, row_number, sku, quantity, unit_price, created_at)
            SELECT * FROM UNNEST(@ids, @tenants, @op_ids, @rows, @skus, @quantities, @prices, @created_ats)
            ON CONFLICT (tenant_id, operation_id, row_number) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("ids", ids);
        cmd.Parameters.AddWithValue("tenants", tenants);
        cmd.Parameters.AddWithValue("op_ids", opIds);
        cmd.Parameters.AddWithValue("rows", rows);
        cmd.Parameters.AddWithValue("skus", skus);
        cmd.Parameters.AddWithValue("quantities", quantities);
        cmd.Parameters.AddWithValue("prices", prices);
        cmd.Parameters.AddWithValue("created_ats", createdAts);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertRowErrorsIdempotentlyAsync(
        NpgsqlConnection connection,
        Guid operationId,
        string tenantId,
        IReadOnlyList<ImportRowErrorRecord> errors,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var count = errors.Count;
        var ids = new Guid[count];
        var tenants = new string[count];
        var opIds = new Guid[count];
        var rows = new int[count];
        var codes = new string[count];
        var messages = new string[count];
        var createdAts = new DateTimeOffset[count];

        for (var i = 0; i < count; i++)
        {
            ids[i] = Guid.NewGuid();
            tenants[i] = tenantId;
            opIds[i] = operationId;
            rows[i] = errors[i].RowNumber;
            codes[i] = errors[i].Code;
            messages[i] = errors[i].Message.Length <= 512 ? errors[i].Message : errors[i].Message[..512];
            createdAts[i] = now;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO import_row_errors (id, tenant_id, operation_id, row_number, code, message, created_at)
            SELECT * FROM UNNEST(@ids, @tenants, @op_ids, @rows, @codes, @messages, @created_ats)
            ON CONFLICT (tenant_id, operation_id, row_number) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("ids", ids);
        cmd.Parameters.AddWithValue("tenants", tenants);
        cmd.Parameters.AddWithValue("op_ids", opIds);
        cmd.Parameters.AddWithValue("rows", rows);
        cmd.Parameters.AddWithValue("codes", codes);
        cmd.Parameters.AddWithValue("messages", messages);
        cmd.Parameters.AddWithValue("created_ats", createdAts);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

using DurableApi.Domain.Imports;

namespace DurableApi.Application.Imports;

public enum WorkIterationOutcome
{
    NoWorkAvailable = 0,
    Completed = 1,
    Cancelled = 2,
    Failed = 3,
    LeaseLost = 4,
}

public sealed class ProcessImportWorkCommandHandler
{
    private readonly IWorkerWorkRepository _workRepository;
    private readonly IImportTelemetry _telemetry;
    private readonly TimeProvider _timeProvider;
    private readonly WorkProcessingSettings _processingSettings;
    private readonly ImportRetentionSettings _retentionSettings;

    public ProcessImportWorkCommandHandler(
        IWorkerWorkRepository workRepository,
        IImportTelemetry telemetry,
        TimeProvider timeProvider,
        WorkProcessingSettings processingSettings,
        ImportRetentionSettings retentionSettings)
    {
        _workRepository = workRepository;
        _telemetry = telemetry;
        _timeProvider = timeProvider;
        _processingSettings = processingSettings;
        _retentionSettings = retentionSettings;
    }

    public async Task<WorkIterationOutcome> ProcessNextAsync(string workerId, CancellationToken cancellationToken)
    {
        ClaimedWork? claimed;
        using (_telemetry.StartClaimActivity(workerId))
        {
            claimed = await _workRepository.ClaimNextWorkAsync(
                workerId,
                _processingSettings.LeaseDuration,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);
        }

        if (claimed is null)
        {
            return WorkIterationOutcome.NoWorkAvailable;
        }

        _telemetry.RecordClaimed(workerId);
        return await ProcessClaimedAsync(workerId, claimed, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkIterationOutcome> ProcessClaimedAsync(
        string workerId,
        ClaimedWork claimed,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);

        var operation = claimed.Operation;
        using var processActivity = _telemetry.StartProcessActivity(
            operation.Id,
            operation.TenantId,
            operation.TraceParent);

        if (operation.Status == ImportOperationStatus.CancelRequested)
        {
            return await CompleteAsCancelledAsync(
                operation.Id,
                claimed.LeaseGeneration,
                operation.ProcessedRows,
                operation.AcceptedRows,
                operation.RejectedRows,
                cancellationToken).ConfigureAwait(false);
        }

        if (!TryParseRows(claimed.PayloadBytes, out var allRows))
        {
            return await CompleteAsFailedAsync(operation.Id, claimed.LeaseGeneration, "CORRUPT_PAYLOAD", cancellationToken).ConfigureAwait(false);
        }

        var seenSkus = ReplaySeenSkus(allRows, operation.ProcessedRows);
        var state = new ProcessingCounters(operation.ProcessedRows, operation.AcceptedRows, operation.RejectedRows);
        var chunkOutcome = await ProcessRemainingChunksAsync(workerId, claimed, allRows, seenSkus, state, cancellationToken).ConfigureAwait(false);
        if (chunkOutcome.HasValue)
        {
            return chunkOutcome.Value;
        }

        return await FinalizeOperationAsync(operation.Id, claimed.LeaseGeneration, state, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkIterationOutcome?> ProcessRemainingChunksAsync(
        string workerId,
        ClaimedWork claimed,
        IReadOnlyList<CsvParsedRow> allRows,
        HashSet<string> seenSkus,
        ProcessingCounters state,
        CancellationToken cancellationToken)
    {
        var lastHeartbeat = _timeProvider.GetUtcNow();
        var chunkSize = Math.Max(1, _processingSettings.ChunkSize);
        var index = claimed.Operation.ProcessedRows;

        while (index < allRows.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!await EnsureHeartbeatAsync(workerId, claimed, lastHeartbeat, cancellationToken).ConfigureAwait(false))
            {
                return WorkIterationOutcome.LeaseLost;
            }

            if (_timeProvider.GetUtcNow() - lastHeartbeat >= _processingSettings.HeartbeatInterval)
            {
                lastHeartbeat = _timeProvider.GetUtcNow();
            }

            var end = Math.Min(allRows.Count, index + chunkSize);
            var (accepted, errors) = ValidateChunk(allRows, index, end, seenSkus, state);

            var outcome = await _workRepository.CommitRowChunkAsync(
                claimed.Operation.Id,
                claimed.Operation.TenantId,
                claimed.LeaseGeneration,
                accepted,
                errors,
                state.ProcessedRows,
                state.AcceptedRows,
                state.RejectedRows,
                _timeProvider.GetUtcNow(),
                cancellationToken).ConfigureAwait(false);

            if (outcome == ChunkCommitOutcome.LeaseLost)
            {
                return WorkIterationOutcome.LeaseLost;
            }

            if (outcome == ChunkCommitOutcome.CancelRequested)
            {
                return await CompleteAsCancelledAsync(
                    claimed.Operation.Id,
                    claimed.LeaseGeneration,
                    state.ProcessedRows,
                    state.AcceptedRows,
                    state.RejectedRows,
                    cancellationToken).ConfigureAwait(false);
            }

            index = end;
            if (_processingSettings.PerChunkDelayMs > 0 && index < allRows.Count)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(_processingSettings.PerChunkDelayMs), _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }

        return null;
    }

    private async Task<bool> EnsureHeartbeatAsync(
        string workerId,
        ClaimedWork claimed,
        DateTimeOffset lastHeartbeat,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (now - lastHeartbeat < _processingSettings.HeartbeatInterval)
        {
            return true;
        }

        return await _workRepository.HeartbeatLeaseAsync(
            claimed.Operation.Id,
            claimed.LeaseGeneration,
            workerId,
            _processingSettings.LeaseDuration,
            now,
            cancellationToken).ConfigureAwait(false);
    }

    private (List<ValidatedOrderLine> Accepted, List<ImportRowErrorRecord> Errors) ValidateChunk(
        IReadOnlyList<CsvParsedRow> allRows,
        int start,
        int end,
        HashSet<string> seenSkus,
        ProcessingCounters state)
    {
        var accepted = new List<ValidatedOrderLine>(end - start);
        var errors = new List<ImportRowErrorRecord>();

        for (var i = start; i < end; i++)
        {
            var validation = OrderLineValidator.Validate(allRows[i], seenSkus);
            state.ProcessedRows++;
            if (validation.IsValid && validation.Line is not null)
            {
                state.AcceptedRows++;
                accepted.Add(validation.Line);
            }
            else
            {
                state.RejectedRows++;
                var code = validation.ErrorCode ?? "INVALID_ROW";
                _telemetry.RecordRowFailure(code);
                errors.Add(new ImportRowErrorRecord(
                    allRows[i].RowNumber,
                    code,
                    validation.ErrorMessage ?? "Row validation failed."));
            }
        }

        return (accepted, errors);
    }

    private async Task<WorkIterationOutcome> FinalizeOperationAsync(
        Guid operationId,
        long leaseGeneration,
        ProcessingCounters state,
        CancellationToken cancellationToken)
    {
        var completed = await _workRepository.CompleteOperationAsync(
            operationId,
            leaseGeneration,
            Guid.NewGuid(),
            state.ProcessedRows,
            state.AcceptedRows,
            state.RejectedRows,
            _timeProvider.GetUtcNow(),
            _retentionSettings.RetentionWindow,
            _retentionSettings.TombstoneWindow,
            cancellationToken).ConfigureAwait(false);

        if (completed)
        {
            _telemetry.RecordCompleted("succeeded");
            return WorkIterationOutcome.Completed;
        }

        return await CompleteAsCancelledAsync(
            operationId,
            leaseGeneration,
            state.ProcessedRows,
            state.AcceptedRows,
            state.RejectedRows,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorkIterationOutcome> CompleteAsCancelledAsync(
        Guid operationId,
        long leaseGeneration,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        CancellationToken cancellationToken)
    {
        var cancelled = await _workRepository.MarkCancelledAsync(
            operationId,
            leaseGeneration,
            processedRows,
            acceptedRows,
            rejectedRows,
            _timeProvider.GetUtcNow(),
            _retentionSettings.RetentionWindow,
            _retentionSettings.TombstoneWindow,
            cancellationToken).ConfigureAwait(false);

        if (!cancelled)
        {
            return WorkIterationOutcome.LeaseLost;
        }

        _telemetry.RecordCancelled();
        return WorkIterationOutcome.Cancelled;
    }

    private async Task<WorkIterationOutcome> CompleteAsFailedAsync(
        Guid operationId,
        long leaseGeneration,
        string errorCode,
        CancellationToken cancellationToken)
    {
        var failed = await _workRepository.MarkFailedAsync(
            operationId,
            leaseGeneration,
            errorCode,
            _timeProvider.GetUtcNow(),
            _retentionSettings.RetentionWindow,
            _retentionSettings.TombstoneWindow,
            cancellationToken).ConfigureAwait(false);

        if (!failed)
        {
            return WorkIterationOutcome.LeaseLost;
        }

        _telemetry.RecordCompleted("failed");
        return WorkIterationOutcome.Failed;
    }

    private static bool TryParseRows(byte[] payloadBytes, out IReadOnlyList<CsvParsedRow> rows)
    {
        try
        {
            rows = CsvParser.ParseDataRows(payloadBytes);
            return true;
        }
        catch (InvalidOperationException)
        {
            rows = [];
            return false;
        }
    }

    private static HashSet<string> ReplaySeenSkus(IReadOnlyList<CsvParsedRow> allRows, int resumeFromRow)
    {
        var seenSkus = new HashSet<string>(StringComparer.Ordinal);
        if (resumeFromRow <= 0)
        {
            return seenSkus;
        }

        foreach (var priorRow in allRows)
        {
            if (priorRow.RowNumber > resumeFromRow)
            {
                break;
            }

            _ = OrderLineValidator.Validate(priorRow, seenSkus);
        }

        return seenSkus;
    }

    private sealed class ProcessingCounters
    {
        public ProcessingCounters(int processedRows, int acceptedRows, int rejectedRows)
        {
            ProcessedRows = processedRows;
            AcceptedRows = acceptedRows;
            RejectedRows = rejectedRows;
        }

        public int ProcessedRows { get; set; }
        public int AcceptedRows { get; set; }
        public int RejectedRows { get; set; }
    }
}

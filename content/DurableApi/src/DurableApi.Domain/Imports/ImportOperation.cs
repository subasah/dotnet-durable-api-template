namespace DurableApi.Domain.Imports;

public sealed class ImportOperation
{
    private ImportOperation(
        Guid id,
        string tenantId,
        string idempotencyKey,
        string payloadSha256,
        string originalFileName,
        long byteLength,
        int declaredRowCount,
        ImportOperationStatus status,
        int version,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        Guid? resultId,
        string? errorCode,
        string? traceParent,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? completedAt,
        DateTimeOffset? expiresAt,
        DateTimeOffset? tombstoneUntil)
    {
        Id = id;
        TenantId = tenantId;
        IdempotencyKey = idempotencyKey;
        PayloadSha256 = payloadSha256;
        OriginalFileName = originalFileName;
        ByteLength = byteLength;
        DeclaredRowCount = declaredRowCount;
        Status = status;
        Version = version;
        ProcessedRows = processedRows;
        AcceptedRows = acceptedRows;
        RejectedRows = rejectedRows;
        ResultId = resultId;
        ErrorCode = errorCode;
        TraceParent = traceParent;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        CompletedAt = completedAt;
        ExpiresAt = expiresAt;
        TombstoneUntil = tombstoneUntil;
    }

    public Guid Id { get; }
    public string TenantId { get; }
    public string IdempotencyKey { get; }
    public string PayloadSha256 { get; }
    public string OriginalFileName { get; }
    public long ByteLength { get; }
    public int DeclaredRowCount { get; }
    public ImportOperationStatus Status { get; private set; }
    public int Version { get; private set; }
    public int ProcessedRows { get; private set; }
    public int AcceptedRows { get; private set; }
    public int RejectedRows { get; private set; }
    public Guid? ResultId { get; private set; }
    public string? ErrorCode { get; private set; }
    public string? TraceParent { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }
    public DateTimeOffset? TombstoneUntil { get; private set; }

    public static ImportOperation CreateNew(
        Guid id,
        string tenantId,
        IdempotencyKey idempotencyKey,
        string payloadSha256,
        string originalFileName,
        long byteLength,
        int declaredRowCount,
        string? traceParent,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadSha256);

        return new ImportOperation(
            id,
            tenantId,
            idempotencyKey.Value,
            payloadSha256.ToLowerInvariant(),
            string.IsNullOrWhiteSpace(originalFileName) ? "import.csv" : originalFileName,
            byteLength,
            declaredRowCount,
            ImportOperationStatus.Queued,
            version: 1,
            processedRows: 0,
            acceptedRows: 0,
            rejectedRows: 0,
            resultId: null,
            errorCode: null,
            traceParent: traceParent,
            createdAt: now,
            updatedAt: now,
            completedAt: null,
            expiresAt: null,
            tombstoneUntil: null);
    }

    public static ImportOperation Rehydrate(
        Guid id,
        string tenantId,
        string idempotencyKey,
        string payloadSha256,
        string originalFileName,
        long byteLength,
        int declaredRowCount,
        ImportOperationStatus status,
        int version,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        Guid? resultId,
        string? errorCode,
        string? traceParent,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? completedAt,
        DateTimeOffset? expiresAt,
        DateTimeOffset? tombstoneUntil) =>
        new(
            id,
            tenantId,
            idempotencyKey,
            payloadSha256,
            originalFileName,
            byteLength,
            declaredRowCount,
            status,
            version,
            processedRows,
            acceptedRows,
            rejectedRows,
            resultId,
            errorCode,
            traceParent,
            createdAt,
            updatedAt,
            completedAt,
            expiresAt,
            tombstoneUntil);

    public IdempotencyComparison ComparePayloadHash(string incomingSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(incomingSha256);
        return string.Equals(PayloadSha256, incomingSha256, StringComparison.OrdinalIgnoreCase)
            ? IdempotencyComparison.Match
            : IdempotencyComparison.Conflict;
    }

    public void StartOrResume(DateTimeOffset now)
    {
        if (Status.IsTerminal())
        {
            throw new InvalidOperationTransitionException(
                $"Cannot start or resume operation {Id} because it is in terminal status '{Status}'.");
        }

        if (Status == ImportOperationStatus.Queued)
        {
            Status = ImportOperationStatus.Running;
        }

        Version++;
        UpdatedAt = now;
    }

    public void RecordProgress(int processedRows, int acceptedRows, int rejectedRows, DateTimeOffset now)
    {
        if (Status.IsTerminal())
        {
            throw new InvalidOperationTransitionException(
                $"Cannot record progress on operation {Id} because it is in terminal status '{Status}'.");
        }

        if (processedRows < ProcessedRows || acceptedRows < AcceptedRows || rejectedRows < RejectedRows)
        {
            throw new InvalidOperationTransitionException("Progress counters must be monotonically non-decreasing.");
        }

        if (acceptedRows + rejectedRows != processedRows)
        {
            throw new InvalidOperationTransitionException("Accepted plus rejected rows must equal processed rows.");
        }

        ProcessedRows = processedRows;
        AcceptedRows = acceptedRows;
        RejectedRows = rejectedRows;
        Version++;
        UpdatedAt = now;
    }

    public bool RequestCancellation(DateTimeOffset now)
    {
        if (Status.IsTerminal() || Status == ImportOperationStatus.CancelRequested)
        {
            return false;
        }

        Status = ImportOperationStatus.CancelRequested;
        Version++;
        UpdatedAt = now;
        return true;
    }

    public void CompleteSuccess(
        Guid resultId,
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow)
    {
        if (Status.IsTerminal())
        {
            throw new InvalidOperationTransitionException(
                $"Cannot complete operation {Id} because it is already in terminal status '{Status}'.");
        }

        if (Status == ImportOperationStatus.CancelRequested)
        {
            throw new InvalidOperationTransitionException(
                $"Cannot mark operation {Id} as succeeded because cancellation was requested.");
        }

        if (acceptedRows + rejectedRows != processedRows)
        {
            throw new InvalidOperationTransitionException("Accepted plus rejected rows must equal processed rows.");
        }

        ProcessedRows = processedRows;
        AcceptedRows = acceptedRows;
        RejectedRows = rejectedRows;
        ResultId = resultId;
        ErrorCode = null;
        Status = ImportOperationStatus.Succeeded;
        Version++;
        UpdatedAt = now;
        CompletedAt = now;
        ExpiresAt = now.Add(retentionWindow);
        TombstoneUntil = now.Add(retentionWindow).Add(tombstoneWindow);
    }

    public void MarkCancelled(
        int processedRows,
        int acceptedRows,
        int rejectedRows,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow)
    {
        if (Status.IsTerminal())
        {
            throw new InvalidOperationTransitionException(
                $"Cannot cancel operation {Id} because it is already in terminal status '{Status}'.");
        }

        if (acceptedRows + rejectedRows != processedRows)
        {
            throw new InvalidOperationTransitionException("Accepted plus rejected rows must equal processed rows.");
        }

        ProcessedRows = processedRows;
        AcceptedRows = acceptedRows;
        RejectedRows = rejectedRows;
        Status = ImportOperationStatus.Cancelled;
        Version++;
        UpdatedAt = now;
        CompletedAt = now;
        ExpiresAt = now.Add(retentionWindow);
        TombstoneUntil = now.Add(retentionWindow).Add(tombstoneWindow);
    }

    public void Fail(
        string errorCode,
        DateTimeOffset now,
        TimeSpan retentionWindow,
        TimeSpan tombstoneWindow)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);

        if (Status.IsTerminal())
        {
            throw new InvalidOperationTransitionException(
                $"Cannot fail operation {Id} because it is already in terminal status '{Status}'.");
        }

        Status = ImportOperationStatus.Failed;
        ErrorCode = errorCode;
        ResultId = null;
        Version++;
        UpdatedAt = now;
        CompletedAt = now;
        ExpiresAt = now.Add(retentionWindow);
        TombstoneUntil = now.Add(retentionWindow).Add(tombstoneWindow);
    }

    public RetentionState GetRetentionState(DateTimeOffset now)
    {
        if (ExpiresAt is null || now < ExpiresAt.Value)
        {
            return RetentionState.Active;
        }

        if (TombstoneUntil is not null && now < TombstoneUntil.Value)
        {
            return RetentionState.Tombstoned;
        }

        return RetentionState.Purged;
    }
}

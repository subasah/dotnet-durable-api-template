using DurableApi.Domain.Imports;

namespace DurableApi.Application.Imports;

public sealed class GetOperationQueryHandler
{
    private readonly IImportRepository _repository;
    private readonly TimeProvider _timeProvider;

    public GetOperationQueryHandler(IImportRepository repository, TimeProvider timeProvider)
    {
        _repository = repository;
        _timeProvider = timeProvider;
    }

    public async Task<GetOperationResult> HandleAsync(
        string tenantId,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var operation = await _repository.GetOperationAsync(tenantId, operationId, cancellationToken).ConfigureAwait(false);
        if (operation is null)
        {
            return new GetOperationResult(OperationLookupOutcome.NotFound, null);
        }

        return operation.GetRetentionState(_timeProvider.GetUtcNow()) switch
        {
            RetentionState.Active => new GetOperationResult(OperationLookupOutcome.Found, OperationContract.FromDomain(operation)),
            RetentionState.Tombstoned => new GetOperationResult(OperationLookupOutcome.ExpiredTombstone, null),
            RetentionState.Purged => new GetOperationResult(OperationLookupOutcome.NotFound, null),
            _ => new GetOperationResult(OperationLookupOutcome.NotFound, null),
        };
    }
}

public sealed class GetOperationErrorsQueryHandler
{
    private readonly IImportRepository _repository;
    private readonly TimeProvider _timeProvider;

    public GetOperationErrorsQueryHandler(IImportRepository repository, TimeProvider timeProvider)
    {
        _repository = repository;
        _timeProvider = timeProvider;
    }

    public async Task<GetOperationErrorsResult> HandleAsync(
        string tenantId,
        Guid operationId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var operation = await _repository.GetOperationAsync(tenantId, operationId, cancellationToken).ConfigureAwait(false);
        if (operation is null)
        {
            return new GetOperationErrorsResult(OperationLookupOutcome.NotFound, null);
        }

        var retention = operation.GetRetentionState(_timeProvider.GetUtcNow());
        if (retention == RetentionState.Tombstoned)
        {
            return new GetOperationErrorsResult(OperationLookupOutcome.ExpiredTombstone, null);
        }

        if (retention == RetentionState.Purged)
        {
            return new GetOperationErrorsResult(OperationLookupOutcome.NotFound, null);
        }

        var normalizedPage = page < 1 ? 1 : page;
        var normalizedSize = Math.Clamp(pageSize, 1, 500);
        var errors = await _repository.GetRowErrorsAsync(tenantId, operationId, normalizedPage, normalizedSize, cancellationToken).ConfigureAwait(false);
        return new GetOperationErrorsResult(OperationLookupOutcome.Found, errors);
    }
}

public sealed class CancelOperationCommandHandler
{
    private readonly IImportRepository _repository;
    private readonly IImportTelemetry _telemetry;
    private readonly TimeProvider _timeProvider;

    public CancelOperationCommandHandler(
        IImportRepository repository,
        IImportTelemetry telemetry,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _telemetry = telemetry;
        _timeProvider = timeProvider;
    }

    public async Task<GetOperationResult> HandleAsync(
        string tenantId,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var existing = await _repository.GetOperationAsync(tenantId, operationId, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return new GetOperationResult(OperationLookupOutcome.NotFound, null);
        }

        var retention = existing.GetRetentionState(now);
        if (retention == RetentionState.Tombstoned)
        {
            return new GetOperationResult(OperationLookupOutcome.ExpiredTombstone, null);
        }

        if (retention == RetentionState.Purged)
        {
            return new GetOperationResult(OperationLookupOutcome.NotFound, null);
        }

        var updated = await _repository.RequestCancellationAsync(tenantId, operationId, now, cancellationToken).ConfigureAwait(false);
        if (updated is null)
        {
            return new GetOperationResult(OperationLookupOutcome.NotFound, null);
        }

        if (updated.Status == ImportOperationStatus.CancelRequested && existing.Status != ImportOperationStatus.CancelRequested)
        {
            _telemetry.RecordCancelled();
        }

        return new GetOperationResult(OperationLookupOutcome.Found, OperationContract.FromDomain(updated));
    }
}

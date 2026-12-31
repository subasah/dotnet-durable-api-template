using System.Security.Cryptography;
using DurableApi.Domain.Imports;

namespace DurableApi.Application.Imports;

public sealed class SubmitImportCommandHandler
{
    private readonly IImportRepository _repository;
    private readonly IImportTelemetry _telemetry;
    private readonly TimeProvider _timeProvider;

    public SubmitImportCommandHandler(
        IImportRepository repository,
        IImportTelemetry telemetry,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _telemetry = telemetry;
        _timeProvider = timeProvider;
    }

    public async Task<SubmitImportResult> HandleAsync(
        SubmitImportCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!IdempotencyKey.TryCreate(command.IdempotencyKeyHeader, out var idempotencyKey, out var keyError))
        {
            return ValidationError("INVALID_IDEMPOTENCY_KEY", keyError);
        }

        var intake = CsvParser.ValidateIntake(command.FileBytes);
        if (!intake.IsValid)
        {
            return ValidationError(intake.ErrorCode, intake.ErrorMessage);
        }

        var operationId = Guid.NewGuid();
        using var activity = _telemetry.StartSubmitActivity(operationId, command.TenantId);

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(command.FileBytes));
        var now = _timeProvider.GetUtcNow();
        var operation = ImportOperation.CreateNew(
            operationId,
            command.TenantId,
            idempotencyKey!,
            sha256,
            command.FileName,
            command.FileBytes.LongLength,
            intake.DataRowCount,
            command.TraceParent,
            now);

        var persisted = await _repository.CreateOrGetByIdempotencyKeyAsync(
            operation,
            command.FileBytes,
            now,
            cancellationToken).ConfigureAwait(false);

        if (persisted.IdempotencyConflict)
        {
            return new SubmitImportResult(
                SubmitImportOutcome.IdempotencyConflict,
                null,
                "IDEMPOTENCY_CONFLICT",
                "An import operation with the same Idempotency-Key already exists with a different payload.");
        }

        if (persisted.Created)
        {
            _telemetry.RecordSubmitted(command.TenantId);
        }

        return new SubmitImportResult(
            persisted.Created ? SubmitImportOutcome.Created : SubmitImportOutcome.Replayed,
            OperationContract.FromDomain(persisted.Operation),
            null,
            null);
    }

    private static SubmitImportResult ValidationError(string? code, string? message) =>
        new(SubmitImportOutcome.ValidationFailed, null, code, message);
}

using DurableApi.Domain.Imports;

namespace DurableApi.Application.Imports;

public sealed record OperationProgressContract(
    int ProcessedRows,
    int AcceptedRows,
    int RejectedRows);

public sealed record OperationResultContract(
    Guid ResultId,
    int AcceptedRows,
    int RejectedRows);

public sealed record OperationErrorContract(string Code);

public sealed record OperationContract(
    Guid Id,
    string Status,
    int Version,
    OperationProgressContract Progress,
    OperationResultContract? Result,
    OperationErrorContract? Error)
{
    public static OperationContract FromDomain(ImportOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var progress = new OperationProgressContract(
            operation.ProcessedRows,
            operation.AcceptedRows,
            operation.RejectedRows);

        OperationResultContract? result = operation.Status == ImportOperationStatus.Succeeded && operation.ResultId.HasValue
            ? new OperationResultContract(
                operation.ResultId.Value,
                operation.AcceptedRows,
                operation.RejectedRows)
            : null;

        OperationErrorContract? error = operation.Status == ImportOperationStatus.Failed && !string.IsNullOrEmpty(operation.ErrorCode)
            ? new OperationErrorContract(operation.ErrorCode)
            : null;

        return new OperationContract(
            operation.Id,
            operation.Status.ToWireString(),
            operation.Version,
            progress,
            result,
            error);
    }
}

public sealed record ImportRowErrorContract(
    int RowNumber,
    string Code,
    string Message);

public sealed record PagedRowErrorsContract(
    IReadOnlyList<ImportRowErrorContract> Items,
    int Page,
    int PageSize,
    int TotalCount);

namespace DurableApi.Infrastructure.Persistence.Entities;

internal sealed class ImportOperationEntity
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string PayloadSha256 { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public long ByteLength { get; set; }
    public int DeclaredRowCount { get; set; }
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public int ProcessedRows { get; set; }
    public int AcceptedRows { get; set; }
    public int RejectedRows { get; set; }
    public Guid? ResultId { get; set; }
    public string? ErrorCode { get; set; }
    public string? TraceParent { get; set; }
    public string ChecksumAlgorithm { get; set; } = "sha256";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? TombstoneUntil { get; set; }
}

internal sealed class ImportPayloadEntity
{
    public Guid OperationId { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public byte[] Content { get; set; } = [];
    public string Sha256 { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class ImportWorkItemEntity
{
    public Guid OperationId { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public long LeaseGeneration { get; set; }
    public int RetryCount { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class AcceptedOrderLineEntity
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public Guid OperationId { get; set; }
    public int RowNumber { get; set; }
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class ImportRowErrorEntity
{
    public Guid Id { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public Guid OperationId { get; set; }
    public int RowNumber { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

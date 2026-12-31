namespace DurableApi.Domain.Imports;

public static class CsvLimits
{
    public const int MaxFileBytes = 1024 * 1024; // 1 MiB
    public const int MaxDataRows = 10_000;
    public const string ExpectedHeader = "sku,quantity,unit_price";
}

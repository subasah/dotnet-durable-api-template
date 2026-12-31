using System.Globalization;
using System.Text.RegularExpressions;

namespace DurableApi.Domain.Imports;

public sealed record ValidatedOrderLine(
    int RowNumber,
    string Sku,
    int Quantity,
    decimal UnitPrice);

public sealed record OrderLineValidationResult(
    bool IsValid,
    ValidatedOrderLine? Line,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static OrderLineValidationResult Valid(ValidatedOrderLine line) =>
        new(true, line, null, null);

    public static OrderLineValidationResult Invalid(string errorCode, string errorMessage) =>
        new(false, null, errorCode, errorMessage);
}

public static partial class OrderLineValidator
{
    public const int MaxSkuLength = 64;
    public const int MinQuantity = 1;
    public const int MaxQuantity = 100_000;
    public const decimal MaxUnitPrice = 1_000_000m;

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SkuPattern();

    [GeneratedRegex(@"^\d+(\.\d{1,4})?$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex UnitPricePattern();

    public static OrderLineValidationResult Validate(CsvParsedRow row, ISet<string> seenSkus)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(seenSkus);

        if (row.IsMalformed)
        {
            return OrderLineValidationResult.Invalid(
                "INVALID_ROW_FORMAT",
                row.ErrorMessage ?? "Row format is invalid.");
        }

        if (string.IsNullOrEmpty(row.Sku) || row.Sku.Length > MaxSkuLength || !SkuPattern().IsMatch(row.Sku))
        {
            return OrderLineValidationResult.Invalid(
                "INVALID_SKU",
                "SKU must be 1 to 64 characters using letters, digits, '.', '_', or '-'.");
        }

        if (!seenSkus.Add(row.Sku))
        {
            return OrderLineValidationResult.Invalid(
                "DUPLICATE_SKU",
                $"Duplicate SKU '{row.Sku}' in file.");
        }

        if (!int.TryParse(row.QuantityRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity)
            || quantity < MinQuantity
            || quantity > MaxQuantity)
        {
            return OrderLineValidationResult.Invalid(
                "INVALID_QUANTITY",
                $"Quantity must be an integer from {MinQuantity} to {MaxQuantity}.");
        }

        if (!UnitPricePattern().IsMatch(row.UnitPriceRaw)
            || !decimal.TryParse(row.UnitPriceRaw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var unitPrice)
            || unitPrice <= 0m
            || unitPrice > MaxUnitPrice)
        {
            return OrderLineValidationResult.Invalid(
                "INVALID_UNIT_PRICE",
                $"Unit price must be a decimal greater than 0 and at most {MaxUnitPrice} with at most 4 fractional digits.");
        }

        return OrderLineValidationResult.Valid(new ValidatedOrderLine(row.RowNumber, row.Sku, quantity, unitPrice));
    }
}

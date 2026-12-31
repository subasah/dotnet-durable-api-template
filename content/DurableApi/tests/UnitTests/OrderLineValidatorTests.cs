using DurableApi.Domain.Imports;
using Xunit;

namespace DurableApi.UnitTests;

public sealed class OrderLineValidatorTests
{
    [Theory]
    [InlineData("A", "1", "0.0001")]
    [InlineData("SKU_123.abc-XYZ", "100000", "1000000")]
    [InlineData("item.01", "42", "19.9500")]
    public void Validate_ValidRows_Succeeds(string sku, string qty, string price)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = OrderLineValidator.Validate(new CsvParsedRow(1, false, null, sku, qty, price), seen);

        Assert.True(result.IsValid);
        Assert.NotNull(result.Line);
        Assert.Equal(sku, result.Line.Sku);
    }

    [Theory]
    [InlineData("", "INVALID_SKU")]
    [InlineData("BAD SKU", "INVALID_SKU")]
    [InlineData("SKU@1", "INVALID_SKU")]
    public void Validate_InvalidSku_ReturnsError(string sku, string expectedCode)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = OrderLineValidator.Validate(new CsvParsedRow(1, false, null, sku, "1", "1.00"), seen);

        Assert.False(result.IsValid);
        Assert.Equal(expectedCode, result.ErrorCode);
    }

    [Fact]
    public void Validate_SkuExceedingMaxLength_ReturnsInvalidSku()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var longSku = new string('A', 65);
        var result = OrderLineValidator.Validate(new CsvParsedRow(1, false, null, longSku, "1", "1.00"), seen);

        Assert.False(result.IsValid);
        Assert.Equal("INVALID_SKU", result.ErrorCode);
    }

    [Fact]
    public void Validate_DuplicateSkuInSameFile_RejectsSecondOccurrence()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var first = OrderLineValidator.Validate(new CsvParsedRow(1, false, null, "SKU-1", "1", "10.00"), seen);
        var second = OrderLineValidator.Validate(new CsvParsedRow(2, false, null, "SKU-1", "2", "12.00"), seen);

        Assert.True(first.IsValid);
        Assert.False(second.IsValid);
        Assert.Equal("DUPLICATE_SKU", second.ErrorCode);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("100001")]
    [InlineData("1.5")]
    [InlineData("abc")]
    public void Validate_InvalidQuantity_ReturnsError(string qty)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = OrderLineValidator.Validate(new CsvParsedRow(1, false, null, "SKU-1", qty, "10.00"), seen);

        Assert.False(result.IsValid);
        Assert.Equal("INVALID_QUANTITY", result.ErrorCode);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.0000")]
    [InlineData("-5.00")]
    [InlineData("1000000.0001")]
    [InlineData("1.12345")]
    [InlineData("abc")]
    [InlineData("1e3")]
    public void Validate_InvalidUnitPrice_ReturnsError(string price)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = OrderLineValidator.Validate(new CsvParsedRow(1, false, null, "SKU-1", "1", price), seen);

        Assert.False(result.IsValid);
        Assert.Equal("INVALID_UNIT_PRICE", result.ErrorCode);
    }

    [Fact]
    public void Validate_MalformedRow_ReturnsInvalidRowFormat()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = OrderLineValidator.Validate(new CsvParsedRow(4, true, "bad columns", "", "", ""), seen);

        Assert.False(result.IsValid);
        Assert.Equal("INVALID_ROW_FORMAT", result.ErrorCode);
    }
}

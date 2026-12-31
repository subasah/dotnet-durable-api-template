using System.Globalization;
using System.Text;
using DurableApi.Domain.Imports;
using Xunit;

namespace DurableApi.UnitTests;

public sealed class CsvParserTests
{
    [Fact]
    public void ValidateIntake_EmptyFile_ReturnsInvalid()
    {
        var result = CsvParser.ValidateIntake([]);
        Assert.False(result.IsValid);
        Assert.Equal("EMPTY_FILE", result.ErrorCode);
    }

    [Fact]
    public void ValidateIntake_Over1MiB_ReturnsInvalid()
    {
        var oversized = new byte[CsvLimits.MaxFileBytes + 1];
        var result = CsvParser.ValidateIntake(oversized);
        Assert.False(result.IsValid);
        Assert.Equal("FILE_TOO_LARGE", result.ErrorCode);
    }

    [Fact]
    public void ValidateIntake_InvalidUtf8_ReturnsInvalid()
    {
        var invalidBytes = new byte[] { 0xFF, 0xFE, 0xFD };
        var result = CsvParser.ValidateIntake(invalidBytes);
        Assert.False(result.IsValid);
        Assert.Equal("INVALID_ENCODING", result.ErrorCode);
    }

    [Theory]
    [InlineData("sku,qty,unit_price\nSKU-1,1,1.00\n")]
    [InlineData("SKU,quantity,unit_price\nSKU-1,1,1.00\n")]
    [InlineData("\"sku\",quantity,unit_price\nSKU-1,1,1.00\n")]
    [InlineData("sku,quantity,unit_price,extra\nSKU-1,1,1.00,x\n")]
    [InlineData("sku,quantity,unit_price \nSKU-1,1,1.00\n")]
    public void ValidateIntake_InvalidHeader_ReturnsInvalid(string csv)
    {
        var result = CsvParser.ValidateIntake(Encoding.UTF8.GetBytes(csv));
        Assert.False(result.IsValid);
        Assert.Equal("INVALID_HEADER", result.ErrorCode);
    }

    [Fact]
    public void ValidateIntake_HeaderOnlyAndBom_ReturnsValidZeroRows()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("sku,quantity,unit_price\r\n")).ToArray();
        var result = CsvParser.ValidateIntake(bytes);
        Assert.True(result.IsValid);
        Assert.Equal(0, result.DataRowCount);
    }

    [Fact]
    public void ValidateIntake_ExactMaxRows_Succeeds_AndOverMaxRows_Fails()
    {
        var sb = new StringBuilder("sku,quantity,unit_price\n");
        for (var i = 1; i <= CsvLimits.MaxDataRows; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"SKU-{i},1,1.00\n");
        }

        var exact = CsvParser.ValidateIntake(Encoding.UTF8.GetBytes(sb.ToString()));
        Assert.True(exact.IsValid);
        Assert.Equal(CsvLimits.MaxDataRows, exact.DataRowCount);

        sb.Append("SKU-OVER,1,1.00\n");
        var over = CsvParser.ValidateIntake(Encoding.UTF8.GetBytes(sb.ToString()));
        Assert.False(over.IsValid);
        Assert.Equal("TOO_MANY_ROWS", over.ErrorCode);
    }

    [Fact]
    public void ParseDataRows_HandlesQuotingAndMalformedRows()
    {
        const string csv =
            "sku,quantity,unit_price\r\n" +
            "\"SKU-1\",2,\"19.99\"\r\n" +
            "\"SKU\"\"2\",3,5.00\n" +
            "SKU-3,1\n" +
            "\"bad\"quote,1,2.00\n" +
            "\"unterminated,1,2.00\n";

        var rows = CsvParser.ParseDataRows(Encoding.UTF8.GetBytes(csv));

        Assert.Equal(5, rows.Count);
        Assert.False(rows[0].IsMalformed);
        Assert.Equal("SKU-1", rows[0].Sku);
        Assert.Equal("19.99", rows[0].UnitPriceRaw);

        Assert.False(rows[1].IsMalformed);
        Assert.Equal("SKU\"2", rows[1].Sku);

        Assert.True(rows[2].IsMalformed);
        Assert.Equal(3, rows[2].RowNumber);

        Assert.True(rows[3].IsMalformed);
        Assert.True(rows[4].IsMalformed);
    }
}

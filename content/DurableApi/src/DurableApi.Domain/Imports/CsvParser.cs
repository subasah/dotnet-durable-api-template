using System.Text;

namespace DurableApi.Domain.Imports;

public sealed record CsvIntakeResult(
    bool IsValid,
    string? ErrorCode,
    string? ErrorMessage,
    int DataRowCount)
{
    public static CsvIntakeResult Valid(int dataRowCount) => new(true, null, null, dataRowCount);

    public static CsvIntakeResult Invalid(string errorCode, string errorMessage) =>
        new(false, errorCode, errorMessage, 0);
}

public sealed record CsvParsedRow(
    int RowNumber,
    bool IsMalformed,
    string? ErrorMessage,
    string Sku,
    string QuantityRaw,
    string UnitPriceRaw);

public static class CsvParser
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static CsvIntakeResult ValidateIntake(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            return CsvIntakeResult.Invalid("EMPTY_FILE", "The uploaded CSV file is empty.");
        }

        if (payload.Length > CsvLimits.MaxFileBytes)
        {
            return CsvIntakeResult.Invalid(
                "FILE_TOO_LARGE",
                $"The uploaded CSV file exceeds the maximum allowed size of {CsvLimits.MaxFileBytes} bytes.");
        }

        if (!TryDecodeStrictUtf8(payload, out var content))
        {
            return CsvIntakeResult.Invalid("INVALID_ENCODING", "The uploaded CSV file must be valid UTF-8.");
        }

        var (headerLine, bodyStartIndex) = ReadRawFirstLine(content);
        if (!string.Equals(headerLine, CsvLimits.ExpectedHeader, StringComparison.Ordinal))
        {
            return CsvIntakeResult.Invalid(
                "INVALID_HEADER",
                $"CSV header must be exactly '{CsvLimits.ExpectedHeader}'.");
        }

        var dataRowCount = CountDataRows(content.AsSpan(bodyStartIndex));
        if (dataRowCount > CsvLimits.MaxDataRows)
        {
            return CsvIntakeResult.Invalid(
                "TOO_MANY_ROWS",
                $"The uploaded CSV file exceeds the maximum of {CsvLimits.MaxDataRows} data rows.");
        }

        return CsvIntakeResult.Valid(dataRowCount);
    }

    public static IReadOnlyList<CsvParsedRow> ParseDataRows(ReadOnlySpan<byte> payload)
    {
        if (!TryDecodeStrictUtf8(payload, out var content))
        {
            throw new InvalidOperationException("Stored CSV payload is not valid UTF-8.");
        }

        var (_, bodyStartIndex) = ReadRawFirstLine(content);
        var rows = new List<CsvParsedRow>();
        var body = content.AsSpan(bodyStartIndex);
        var index = 0;
        var rowNumber = 0;

        while (index < body.Length)
        {
            var record = ReadNextRecord(body, ref index);
            rowNumber++;

            if (record.IsMalformed)
            {
                rows.Add(new CsvParsedRow(rowNumber, true, record.ErrorMessage, string.Empty, string.Empty, string.Empty));
                continue;
            }

            if (record.Fields.Count != 3)
            {
                rows.Add(new CsvParsedRow(
                    rowNumber,
                    true,
                    $"Expected 3 columns but found {record.Fields.Count}.",
                    string.Empty,
                    string.Empty,
                    string.Empty));
                continue;
            }

            rows.Add(new CsvParsedRow(
                rowNumber,
                false,
                null,
                record.Fields[0],
                record.Fields[1],
                record.Fields[2]));
        }

        return rows;
    }

    private static bool TryDecodeStrictUtf8(ReadOnlySpan<byte> payload, out string text)
    {
        var span = payload;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        try
        {
            text = StrictUtf8.GetString(span);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    private static (string HeaderLine, int BodyStartIndex) ReadRawFirstLine(string content)
    {
        var lfIndex = content.IndexOf('\n', StringComparison.Ordinal);
        if (lfIndex < 0)
        {
            var header = content.TrimEnd('\r');
            return (header, content.Length);
        }

        var rawHeader = content[..lfIndex].TrimEnd('\r');
        return (rawHeader, lfIndex + 1);
    }

    private static int CountDataRows(ReadOnlySpan<char> body)
    {
        var index = 0;
        var count = 0;
        while (index < body.Length)
        {
            _ = ReadNextRecord(body, ref index);
            count++;
            if (count > CsvLimits.MaxDataRows)
            {
                return count;
            }
        }

        return count;
    }

    private static ParsedRecord ReadNextRecord(ReadOnlySpan<char> span, ref int index)
    {
        var fields = new List<string>(3);
        var current = new StringBuilder();
        var state = new RecordParseState();

        while (index < span.Length)
        {
            var ch = span[index++];
            if (state.InQuotes)
            {
                ConsumeQuotedChar(span, ref index, ch, current, ref state);
                continue;
            }

            if (TryConsumeRecordBoundary(span, ref index, ch, fields, current, ref state))
            {
                break;
            }
        }

        if (state.InQuotes)
        {
            state.Malformed = true;
            state.ErrorMessage = "Unterminated quoted field in row.";
        }

        fields.Add(current.ToString());
        return new ParsedRecord(state.Malformed, state.ErrorMessage, fields);
    }

    private static void ConsumeQuotedChar(
        ReadOnlySpan<char> span,
        ref int index,
        char ch,
        StringBuilder current,
        ref RecordParseState state)
    {
        if (ch == '"')
        {
            if (index < span.Length && span[index] == '"')
            {
                current.Append('"');
                index++;
            }
            else
            {
                state.InQuotes = false;
                state.QuoteClosed = true;
            }
        }
        else
        {
            current.Append(ch);
        }
    }

    private static bool TryConsumeRecordBoundary(
        ReadOnlySpan<char> span,
        ref int index,
        char ch,
        List<string> fields,
        StringBuilder current,
        ref RecordParseState state)
    {
        if (ch == '"' && !state.FieldStarted)
        {
            state.InQuotes = true;
            state.FieldStarted = true;
            return false;
        }

        if (ch == ',')
        {
            fields.Add(current.ToString());
            current.Clear();
            state.ResetField();
            return false;
        }

        if (ch == '\r')
        {
            if (index < span.Length && span[index] == '\n')
            {
                index++;
            }

            return true;
        }

        if (ch == '\n')
        {
            return true;
        }

        if (state.QuoteClosed || ch == '"')
        {
            state.Malformed = true;
            state.ErrorMessage = "Malformed CSV quoting in row.";
        }

        state.FieldStarted = true;
        current.Append(ch);
        return false;
    }

    private struct RecordParseState
    {
        public bool InQuotes;
        public bool FieldStarted;
        public bool QuoteClosed;
        public bool Malformed;
        public string? ErrorMessage;

        public void ResetField()
        {
            FieldStarted = false;
            QuoteClosed = false;
        }
    }

    private readonly record struct ParsedRecord(bool IsMalformed, string? ErrorMessage, List<string> Fields);
}

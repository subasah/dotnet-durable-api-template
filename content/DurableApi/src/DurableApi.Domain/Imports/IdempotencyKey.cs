namespace DurableApi.Domain.Imports;

public sealed record IdempotencyKey
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    private IdempotencyKey(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static bool TryCreate(string? raw, out IdempotencyKey? key, out string? error)
    {
        if (string.IsNullOrEmpty(raw))
        {
            key = null;
            error = "Idempotency-Key header is required.";
            return false;
        }

        if (raw.Length < MinLength || raw.Length > MaxLength)
        {
            key = null;
            error = $"Idempotency-Key must be between {MinLength} and {MaxLength} characters.";
            return false;
        }

        if (raw.Any(ch => ch is < '\x21' or > '\x7E'))
        {
            key = null;
            error = "Idempotency-Key must contain only visible ASCII characters (0x21-0x7E).";
            return false;
        }

        key = new IdempotencyKey(raw);
        error = null;
        return true;
    }
}

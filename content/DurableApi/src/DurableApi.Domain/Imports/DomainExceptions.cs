namespace DurableApi.Domain.Imports;

public enum RetentionState
{
    Active = 0,
    Tombstoned = 1,
    Purged = 2,
}

public enum IdempotencyComparison
{
    Match = 0,
    Conflict = 1,
}

public sealed class InvalidOperationTransitionException : InvalidOperationException
{
    public InvalidOperationTransitionException(string message)
        : base(message)
    {
    }
}

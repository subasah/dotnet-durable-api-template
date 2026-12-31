namespace DurableApi.Domain.Imports;

public static class LeaseGuard
{
    public static bool CanCommit(long expectedGeneration, long currentGeneration) =>
        expectedGeneration > 0 && expectedGeneration == currentGeneration;

    public static bool IsLeaseExpired(DateTimeOffset? leaseExpiresAt, DateTimeOffset now) =>
        leaseExpiresAt is null || leaseExpiresAt.Value <= now;
}

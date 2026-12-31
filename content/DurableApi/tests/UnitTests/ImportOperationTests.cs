using DurableApi.Domain.Imports;
using Xunit;

namespace DurableApi.UnitTests;

public sealed class ImportOperationTests
{
    [Fact]
    public void IdempotencyKey_ValidAndInvalidCases()
    {
        Assert.True(IdempotencyKey.TryCreate("12345678", out var minKey, out _));
        Assert.Equal("12345678", minKey!.Value);

        Assert.True(IdempotencyKey.TryCreate(new string('A', 128), out _, out _));

        Assert.False(IdempotencyKey.TryCreate(null, out _, out _));
        Assert.False(IdempotencyKey.TryCreate("short7", out _, out _));
        Assert.False(IdempotencyKey.TryCreate(new string('A', 129), out _, out _));
        Assert.False(IdempotencyKey.TryCreate("has space", out _, out _));
        Assert.False(IdempotencyKey.TryCreate("nonascii-\u00E9", out _, out _));
    }

    [Fact]
    public void OperationLifecycle_EnforcesTransitionsAndImmutability()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IdempotencyKey.TryCreate("key-12345678", out var key, out _);
        var op = ImportOperation.CreateNew(Guid.NewGuid(), "tenant-a", key!, "ABC", "orders.csv", 100, 2, null, now);

        Assert.Equal(ImportOperationStatus.Queued, op.Status);
        Assert.Equal(1, op.Version);
        Assert.Equal(IdempotencyComparison.Match, op.ComparePayloadHash("abc"));
        Assert.Equal(IdempotencyComparison.Conflict, op.ComparePayloadHash("def"));

        op.StartOrResume(now.AddSeconds(1));
        Assert.Equal(ImportOperationStatus.Running, op.Status);
        Assert.Equal(2, op.Version);

        op.RecordProgress(1, 1, 0, now.AddSeconds(2));
        Assert.Equal(3, op.Version);

        var resultId = Guid.NewGuid();
        op.CompleteSuccess(resultId, 2, 1, 1, now.AddSeconds(3), TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        Assert.Equal(ImportOperationStatus.Succeeded, op.Status);
        Assert.Equal(resultId, op.ResultId);

        Assert.False(op.RequestCancellation(now.AddSeconds(4)));
        Assert.Equal(ImportOperationStatus.Succeeded, op.Status);

        Assert.Throws<InvalidOperationTransitionException>(() => op.StartOrResume(now.AddSeconds(5)));
        Assert.Throws<InvalidOperationTransitionException>(() => op.RecordProgress(2, 1, 1, now.AddSeconds(5)));
        Assert.Throws<InvalidOperationTransitionException>(() =>
            op.CompleteSuccess(Guid.NewGuid(), 2, 2, 0, now.AddSeconds(5), TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
        Assert.Throws<InvalidOperationTransitionException>(() =>
            op.MarkCancelled(2, 1, 1, now.AddSeconds(5), TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
        Assert.Throws<InvalidOperationTransitionException>(() =>
            op.Fail("ERR", now.AddSeconds(5), TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Cancellation_And_Retention_And_LeaseGuard()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IdempotencyKey.TryCreate("key-cancel-01", out var key, out _);
        var op = ImportOperation.CreateNew(Guid.NewGuid(), "tenant-a", key!, "abc", "orders.csv", 10, 1, null, now);

        Assert.True(op.RequestCancellation(now.AddSeconds(1)));
        Assert.Equal(ImportOperationStatus.CancelRequested, op.Status);
        Assert.False(op.RequestCancellation(now.AddSeconds(2)));

        Assert.Throws<InvalidOperationTransitionException>(() =>
            op.CompleteSuccess(Guid.NewGuid(), 1, 1, 0, now.AddSeconds(3), TimeSpan.FromHours(1), TimeSpan.FromHours(1)));

        op.MarkCancelled(0, 0, 0, now.AddSeconds(3), TimeSpan.FromHours(1), TimeSpan.FromHours(2));
        Assert.Equal(ImportOperationStatus.Cancelled, op.Status);

        Assert.Equal(RetentionState.Active, op.GetRetentionState(now.AddMinutes(30)));
        Assert.Equal(RetentionState.Tombstoned, op.GetRetentionState(now.AddHours(1).AddSeconds(3)));
        Assert.Equal(RetentionState.Purged, op.GetRetentionState(now.AddHours(3).AddSeconds(3)));

        Assert.True(LeaseGuard.CanCommit(2, 2));
        Assert.False(LeaseGuard.CanCommit(1, 2));
        Assert.False(LeaseGuard.CanCommit(0, 0));
        Assert.True(LeaseGuard.IsLeaseExpired(null, now));
        Assert.True(LeaseGuard.IsLeaseExpired(now, now));
        Assert.False(LeaseGuard.IsLeaseExpired(now.AddSeconds(1), now));
    }

    [Fact]
    public void StatusWireParsing_CoversAllValues()
    {
        foreach (var status in Enum.GetValues<ImportOperationStatus>())
        {
            var wire = status.ToWireString();
            Assert.Equal(status, ImportOperationStatusExtensions.ParseWireString(wire));
        }

        Assert.Throws<ArgumentException>(() => ImportOperationStatusExtensions.ParseWireString("unknown"));
    }
}

using System.Text;
using DurableApi.Application.Imports;
using DurableApi.Domain.Imports;
using NSubstitute;
using Xunit;

namespace DurableApi.UnitTests;

public sealed class ApplicationHandlersTests
{
    [Fact]
    public async Task SubmitImport_HandlesValidationReplayAndConflict()
    {
        var repo = Substitute.For<IImportRepository>();
        var telemetry = Substitute.For<IImportTelemetry>();
        var time = new TestTimeProvider();
        var handler = new SubmitImportCommandHandler(repo, telemetry, time);

        var badKey = await handler.HandleAsync(
            new SubmitImportCommand("tenant-a", "bad", "f.csv", Encoding.UTF8.GetBytes("sku,quantity,unit_price\n"), null),
            TestContext.Current.CancellationToken);
        Assert.Equal(SubmitImportOutcome.ValidationFailed, badKey.Outcome);

        var badCsv = await handler.HandleAsync(
            new SubmitImportCommand("tenant-a", "valid-key-01", "f.csv", Encoding.UTF8.GetBytes("bad,header\n"), null),
            TestContext.Current.CancellationToken);
        Assert.Equal(SubmitImportOutcome.ValidationFailed, badCsv.Outcome);

        var validBytes = Encoding.UTF8.GetBytes("sku,quantity,unit_price\nSKU-1,1,10.00\n");
        repo.CreateOrGetByIdempotencyKeyAsync(Arg.Any<ImportOperation>(), validBytes, time.GetUtcNow(), Arg.Any<CancellationToken>())
            .Returns(call => new SubmitImportPersistenceResult(true, false, call.Arg<ImportOperation>()));

        var created = await handler.HandleAsync(
            new SubmitImportCommand("tenant-a", "valid-key-01", "f.csv", validBytes, "00-trace-span-01"),
            TestContext.Current.CancellationToken);
        Assert.Equal(SubmitImportOutcome.Created, created.Outcome);
        telemetry.Received(1).RecordSubmitted("tenant-a");

        repo.CreateOrGetByIdempotencyKeyAsync(Arg.Any<ImportOperation>(), validBytes, time.GetUtcNow(), Arg.Any<CancellationToken>())
            .Returns(call => new SubmitImportPersistenceResult(false, true, call.Arg<ImportOperation>()));

        var conflict = await handler.HandleAsync(
            new SubmitImportCommand("tenant-a", "valid-key-01", "f.csv", validBytes, null),
            TestContext.Current.CancellationToken);
        Assert.Equal(SubmitImportOutcome.IdempotencyConflict, conflict.Outcome);
    }

    [Fact]
    public async Task QueryAndCancelHandlers_EnforceRetentionAndTerminalSemantics()
    {
        var repo = Substitute.For<IImportRepository>();
        var telemetry = Substitute.For<IImportTelemetry>();
        var time = new TestTimeProvider();

        IdempotencyKey.TryCreate("key-query-01", out var key, out _);
        var op = ImportOperation.CreateNew(Guid.NewGuid(), "tenant-a", key!, "sha", "f.csv", 10, 1, null, time.GetUtcNow());
        op.StartOrResume(time.GetUtcNow());
        op.CompleteSuccess(Guid.NewGuid(), 1, 1, 0, time.GetUtcNow(), TimeSpan.FromHours(1), TimeSpan.FromHours(1));

        repo.GetOperationAsync("tenant-a", op.Id, Arg.Any<CancellationToken>()).Returns(op);
        repo.RequestCancellationAsync("tenant-a", op.Id, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(op);
        repo.GetRowErrorsAsync("tenant-a", op.Id, 1, 500, Arg.Any<CancellationToken>())
            .Returns(new PagedRowErrorsContract([], 1, 500, 0));

        var getHandler = new GetOperationQueryHandler(repo, time);
        var errorsHandler = new GetOperationErrorsQueryHandler(repo, time);
        var cancelHandler = new CancelOperationCommandHandler(repo, telemetry, time);

        var active = await getHandler.HandleAsync("tenant-a", op.Id, TestContext.Current.CancellationToken);
        Assert.Equal(OperationLookupOutcome.Found, active.Outcome);
        Assert.NotNull(active.Operation!.Result);

        var errResult = await errorsHandler.HandleAsync("tenant-a", op.Id, 0, 9999, TestContext.Current.CancellationToken);
        Assert.Equal(OperationLookupOutcome.Found, errResult.Outcome);

        var cancelTerminal = await cancelHandler.HandleAsync("tenant-a", op.Id, TestContext.Current.CancellationToken);
        Assert.Equal("succeeded", cancelTerminal.Operation!.Status);
        telemetry.DidNotReceive().RecordCancelled();

        time.Advance(TimeSpan.FromHours(1.5));
        var tombstoned = await getHandler.HandleAsync("tenant-a", op.Id, TestContext.Current.CancellationToken);
        Assert.Equal(OperationLookupOutcome.ExpiredTombstone, tombstoned.Outcome);

        time.Advance(TimeSpan.FromHours(1));
        var purged = await getHandler.HandleAsync("tenant-a", op.Id, TestContext.Current.CancellationToken);
        Assert.Equal(OperationLookupOutcome.NotFound, purged.Outcome);
    }

    [Fact]
    public async Task ProcessWorkHandler_ResumesFromCheckpointAndDeduplicatesAcrossBoundary()
    {
        var workRepo = Substitute.For<IWorkerWorkRepository>();
        var telemetry = Substitute.For<IImportTelemetry>();
        var time = new TestTimeProvider();
        var settings = new WorkProcessingSettings { ChunkSize = 2, LeaseDuration = TimeSpan.FromSeconds(15), HeartbeatInterval = TimeSpan.FromSeconds(4) };
        var retention = new ImportRetentionSettings();
        var handler = new ProcessImportWorkCommandHandler(workRepo, telemetry, time, settings, retention);

        var noWork = await handler.ProcessNextAsync("worker-1", TestContext.Current.CancellationToken);
        Assert.Equal(WorkIterationOutcome.NoWorkAvailable, noWork);

        var csv = Encoding.UTF8.GetBytes("sku,quantity,unit_price\nSKU-1,1,10.00\nSKU-2,2,20.00\nSKU-1,5,30.00\nSKU-3,3,30.00\n");
        var op = CreateResumedOperation(csv.Length, time.GetUtcNow());

        workRepo.ClaimNextWorkAsync("worker-1", settings.LeaseDuration, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(new ClaimedWork(op, LeaseGeneration: 2, PayloadBytes: csv));

        workRepo.CommitRowChunkAsync(
            op.Id,
            "tenant-a",
            2,
            Arg.Any<IReadOnlyList<ValidatedOrderLine>>(),
            Arg.Any<IReadOnlyList<ImportRowErrorRecord>>(),
            4,
            3,
            1,
            Arg.Any<DateTimeOffset>(),
            Arg.Any<CancellationToken>())
            .Returns(ChunkCommitOutcome.Committed);

        workRepo.CompleteOperationAsync(
            op.Id,
            2,
            Arg.Any<Guid>(),
            4,
            3,
            1,
            Arg.Any<DateTimeOffset>(),
            retention.RetentionWindow,
            retention.TombstoneWindow,
            Arg.Any<CancellationToken>())
            .Returns(true);

        var outcome = await handler.ProcessNextAsync("worker-1", TestContext.Current.CancellationToken);
        Assert.Equal(WorkIterationOutcome.Completed, outcome);
        telemetry.Received(1).RecordRowFailure("DUPLICATE_SKU");
        telemetry.Received(1).RecordCompleted("succeeded");
    }

    private static ImportOperation CreateResumedOperation(long byteLength, DateTimeOffset now) =>
        ImportOperation.Rehydrate(
            Guid.NewGuid(),
            "tenant-a",
            "key-resume-01",
            "sha",
            "orders.csv",
            byteLength,
            4,
            ImportOperationStatus.Running,
            version: 3,
            processedRows: 2,
            acceptedRows: 2,
            rejectedRows: 0,
            resultId: null,
            errorCode: null,
            traceParent: null,
            createdAt: now,
            updatedAt: now,
            completedAt: null,
            expiresAt: null,
            tombstoneUntil: null);

    [Fact]
    public async Task ProcessWorkHandler_StopsOnLeaseLossOrCancel()
    {
        var workRepo = Substitute.For<IWorkerWorkRepository>();
        var telemetry = Substitute.For<IImportTelemetry>();
        var time = new TestTimeProvider();
        var settings = new WorkProcessingSettings { ChunkSize = 1, LeaseDuration = TimeSpan.FromSeconds(10), HeartbeatInterval = TimeSpan.FromSeconds(2) };
        var retention = new ImportRetentionSettings();
        var handler = new ProcessImportWorkCommandHandler(workRepo, telemetry, time, settings, retention);

        var csv = Encoding.UTF8.GetBytes("sku,quantity,unit_price\nSKU-1,1,10.00\nSKU-2,2,20.00\n");
        IdempotencyKey.TryCreate("key-lease-01", out var key, out _);
        var op = ImportOperation.CreateNew(Guid.NewGuid(), "tenant-a", key!, "sha", "orders.csv", csv.Length, 2, null, time.GetUtcNow());
        op.StartOrResume(time.GetUtcNow());

        workRepo.CommitRowChunkAsync(
            op.Id,
            "tenant-a",
            1,
            Arg.Any<IReadOnlyList<ValidatedOrderLine>>(),
            Arg.Any<IReadOnlyList<ImportRowErrorRecord>>(),
            1,
            1,
            0,
            Arg.Any<DateTimeOffset>(),
            Arg.Any<CancellationToken>())
            .Returns(ChunkCommitOutcome.LeaseLost);

        var lost = await handler.ProcessClaimedAsync("w-1", new ClaimedWork(op, 1, csv), TestContext.Current.CancellationToken);
        Assert.Equal(WorkIterationOutcome.LeaseLost, lost);

        workRepo.CommitRowChunkAsync(
            op.Id,
            "tenant-a",
            1,
            Arg.Any<IReadOnlyList<ValidatedOrderLine>>(),
            Arg.Any<IReadOnlyList<ImportRowErrorRecord>>(),
            1,
            1,
            0,
            Arg.Any<DateTimeOffset>(),
            Arg.Any<CancellationToken>())
            .Returns(ChunkCommitOutcome.CancelRequested);

        workRepo.MarkCancelledAsync(op.Id, 1, 1, 1, 0, Arg.Any<DateTimeOffset>(), retention.RetentionWindow, retention.TombstoneWindow, Arg.Any<CancellationToken>())
            .Returns(true);

        var cancelled = await handler.ProcessClaimedAsync("w-1", new ClaimedWork(op, 1, csv), TestContext.Current.CancellationToken);
        Assert.Equal(WorkIterationOutcome.Cancelled, cancelled);
    }

    [Fact]
    public async Task ProcessWorkHandler_HandlesCancelOnClaim_CorruptPayload_HeartbeatLoss_AndFinalizeFallback()
    {
        var workRepo = Substitute.For<IWorkerWorkRepository>();
        var telemetry = Substitute.For<IImportTelemetry>();
        var time = new TestTimeProvider();
        var settings = new WorkProcessingSettings { ChunkSize = 1, LeaseDuration = TimeSpan.FromSeconds(10), HeartbeatInterval = TimeSpan.FromSeconds(2), PerChunkDelayMs = 1 };
        var retention = new ImportRetentionSettings();
        var handler = new ProcessImportWorkCommandHandler(workRepo, telemetry, time, settings, retention);

        IdempotencyKey.TryCreate("key-edge-01", out var key, out _);
        var cancelOp = ImportOperation.CreateNew(Guid.NewGuid(), "tenant-a", key!, "sha", "o.csv", 10, 1, null, time.GetUtcNow());
        cancelOp.RequestCancellation(time.GetUtcNow());
        workRepo.MarkCancelledAsync(cancelOp.Id, 1, 0, 0, 0, Arg.Any<DateTimeOffset>(), retention.RetentionWindow, retention.TombstoneWindow, Arg.Any<CancellationToken>())
            .Returns(true);
        Assert.Equal(WorkIterationOutcome.Cancelled, await handler.ProcessClaimedAsync("w", new ClaimedWork(cancelOp, 1, []), TestContext.Current.CancellationToken));

        var corruptOp = ImportOperation.CreateNew(Guid.NewGuid(), "tenant-a", key!, "sha", "o.csv", 10, 1, null, time.GetUtcNow());
        corruptOp.StartOrResume(time.GetUtcNow());
        workRepo.MarkFailedAsync(corruptOp.Id, 1, "CORRUPT_PAYLOAD", Arg.Any<DateTimeOffset>(), retention.RetentionWindow, retention.TombstoneWindow, Arg.Any<CancellationToken>())
            .Returns(true);
        Assert.Equal(WorkIterationOutcome.Failed, await handler.ProcessClaimedAsync("w", new ClaimedWork(corruptOp, 1, [0xFF, 0xFE]), TestContext.Current.CancellationToken));

        var csv = Encoding.UTF8.GetBytes("sku,quantity,unit_price\nSKU-1,1,10.00\n");
        var op = ImportOperation.CreateNew(Guid.NewGuid(), "tenant-a", key!, "sha", "o.csv", csv.Length, 1, null, time.GetUtcNow());
        op.StartOrResume(time.GetUtcNow());
        workRepo.CommitRowChunkAsync(op.Id, "tenant-a", 1, Arg.Any<IReadOnlyList<ValidatedOrderLine>>(), Arg.Any<IReadOnlyList<ImportRowErrorRecord>>(), 1, 1, 0, Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(ChunkCommitOutcome.Committed);
        workRepo.CompleteOperationAsync(op.Id, 1, Arg.Any<Guid>(), 1, 1, 0, Arg.Any<DateTimeOffset>(), retention.RetentionWindow, retention.TombstoneWindow, Arg.Any<CancellationToken>())
            .Returns(false);
        workRepo.MarkCancelledAsync(op.Id, 1, 1, 1, 0, Arg.Any<DateTimeOffset>(), retention.RetentionWindow, retention.TombstoneWindow, Arg.Any<CancellationToken>())
            .Returns(false);

        Assert.Equal(WorkIterationOutcome.LeaseLost, await handler.ProcessClaimedAsync("w", new ClaimedWork(op, 1, csv), TestContext.Current.CancellationToken));
    }
}

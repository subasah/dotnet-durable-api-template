using DurableApi.Application.Imports;

namespace DurableApi.Worker;

internal sealed class ImportWorkerService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ImportWorkerService> _logger;
    private readonly TimeSpan _pollInterval;
    private readonly string _workerId;

    public ImportWorkerService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IConfiguration configuration,
        ILogger<ImportWorkerService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
        _pollInterval = TimeSpan.FromMilliseconds(configuration.GetValue("Worker:PollIntervalMs", 250));
        _workerId = $"{Environment.MachineName}-{Environment.ProcessId}-{Guid.NewGuid():N}";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("DurableApi worker {WorkerId} started.", _workerId);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<ProcessImportWorkCommandHandler>();
                var outcome = await handler.ProcessNextAsync(_workerId, stoppingToken).ConfigureAwait(false);

                if (outcome == WorkIterationOutcome.NoWorkAvailable)
                {
                    await Task.Delay(_pollInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error in worker loop for {WorkerId}.", _workerId);
                await Task.Delay(_pollInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
            }
        }

        _logger.LogInformation("DurableApi worker {WorkerId} stopping.", _workerId);
    }
}

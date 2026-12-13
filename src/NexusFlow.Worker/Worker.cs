namespace NexusFlow.Worker;

public sealed class Worker : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Scheduler polling and atomic claims are implemented in the execution milestones.
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}

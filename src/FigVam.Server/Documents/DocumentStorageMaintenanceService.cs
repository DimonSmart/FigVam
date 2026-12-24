using FigVam.Infrastructure.Documents;

namespace FigVam.Server.Documents;

public sealed class DocumentStorageMaintenanceService(SqliteDocumentJournal journal) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await journal.CompactIdleDocumentsAsync(stoppingToken);
    }
}

using LedgerPulse.Api.Contracts;
using LedgerPulse.Api.Hubs;
using LedgerPulse.Api.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Api.Services;

public sealed class MetricsBroadcaster(IDbContextFactory<LedgerDbContext> factory,
    IHubContext<LedgerHub, ILedgerClient> hub, ILogger<MetricsBroadcaster> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var db = await factory.CreateDbContextAsync(stoppingToken);
                var metrics = await db.Database.SqlQueryRaw<SystemMetricsDto>("""
                    SELECT (count(*) FILTER (WHERE "CreatedAt" >= now() - interval '1 second'))::int
                               AS "TransactionsPerSecond",
                           coalesce(sum("Amount"), 0) AS "TotalVolume",
                           count(*) AS "TotalTransactions",
                           (SELECT count(*)::int FROM "ReconciliationAlerts" WHERE "ResolvedAt" IS NULL)
                               AS "OpenDiscrepancyCount"
                    FROM "JournalTransactions"
                    """).SingleAsync(stoppingToken);
                await hub.Clients.All.ReceiveMetrics(metrics);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Metric broadcast failed");
            }
        }
    }
}

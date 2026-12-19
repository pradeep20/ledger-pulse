using LedgerPulse.Api.Contracts;
using LedgerPulse.Api.Domain;
using LedgerPulse.Api.Hubs;
using LedgerPulse.Api.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Api.Services;

public sealed class ReconciliationService(IDbContextFactory<LedgerDbContext> factory,
    IHubContext<LedgerHub, ILedgerClient> hub)
{
    public async Task<SettlementResponse> ProcessAsync(SettlementRequest request, CancellationToken ct)
    {
        var (reference, id, amount) = request;
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Lock even the first occurrence, when there is no settlement row to lock.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({reference}, 0))", ct);
        var duplicate = await db.SettlementRecords.AnyAsync(s => s.ExternalReferenceId == reference, ct);
        var journal = await db.JournalTransactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct);
        var settlement = new SettlementRecord
        {
            TransactionId = id, ExternalReferenceId = reference, SettledAmount = amount
        };
        var alerts = new List<ReconciliationAlert>();
        void Report(AlertType type, string message) => alerts.Add(new ReconciliationAlert
        {
            Type = type, TransactionId = id, SettlementRecordId = settlement.Id,
            ExpectedAmount = journal?.Amount, SettledAmount = amount, Message = message
        });

        if (duplicate)
            Report(AlertType.DuplicateSettlement, $"Repeated settlement for {reference}.");
        if (journal == null || journal.ExternalReferenceId != reference)
            Report(AlertType.MissingLedgerEntry, $"No journal matches {id} and {reference}.");
        if (journal != null && journal.Amount != amount)
            Report(AlertType.AmountMismatch, $"Expected {journal.Amount} for {reference}, received {amount}.");

        settlement.Status = alerts.Count == 0 ? SettlementStatus.Matched : SettlementStatus.Discrepant;
        db.SettlementRecords.Add(settlement);
        db.ReconciliationAlerts.AddRange(alerts);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var results = alerts.Select(a => a.ToDto()).ToArray();
        foreach (var alert in results)
            await hub.Clients.All.ReceiveAlert(alert);
        return new(settlement.Id, settlement.Status, results);
    }
}

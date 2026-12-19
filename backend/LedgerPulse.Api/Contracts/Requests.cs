using LedgerPulse.Api.Domain;

namespace LedgerPulse.Api.Contracts;

public sealed record TransferRequest(Guid SourceAccountId, Guid DestinationAccountId,
    decimal Amount, string IdempotencyKey, string? ExternalReferenceId = null);

public sealed record SettlementRequest(string ExternalReferenceId, Guid TransactionId,
    decimal SettledAmount);

public sealed record SettlementResponse(Guid Id, SettlementStatus Status,
    IReadOnlyList<ReconciliationAlertDto> Alerts);

public sealed record SimulatorStatus(bool IsRunning);
public sealed record ChaosResult(bool ReplayDeduplicated, int SuccessfulDebits, int BlockedDebits);

internal static class LedgerMapping
{
    public static TransactionDto ToDto(this JournalTransaction tx) =>
        new(tx.Id, tx.IdempotencyKey, tx.ExternalReferenceId,
            tx.Entries.Single(e => e.Type == EntryType.Debit).AccountId,
            tx.Entries.Single(e => e.Type == EntryType.Credit).AccountId,
            tx.Amount, tx.CreatedAt);

    public static ReconciliationAlertDto ToDto(this ReconciliationAlert alert) =>
        new(alert.Id, alert.Type, alert.TransactionId, alert.ExpectedAmount,
            alert.SettledAmount, alert.Message, alert.CreatedAt, alert.ResolvedAt);
}

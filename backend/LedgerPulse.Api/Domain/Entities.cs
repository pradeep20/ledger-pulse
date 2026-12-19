namespace LedgerPulse.Api.Domain;

public enum EntryType { Debit, Credit }
public enum SettlementStatus { Pending, Matched, Discrepant }
public enum AlertType { AmountMismatch, MissingLedgerEntry, DuplicateSettlement, BlockedRaceCondition }

public sealed class Account
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public decimal Balance { get; internal set; }
    public bool AllowOverdraft { get; init; }
}

public sealed class JournalTransaction
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string IdempotencyKey { get; init; }
    public required string ExternalReferenceId { get; init; }
    public required decimal Amount { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public ICollection<LedgerEntry> Entries { get; } = new List<LedgerEntry>();
}

public sealed class LedgerEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TransactionId { get; init; }
    public required Guid AccountId { get; init; }
    public required EntryType Type { get; init; }
    public required decimal Amount { get; init; }
}

public sealed class SettlementRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string ExternalReferenceId { get; init; }
    // Preserve unknown transaction IDs and duplicate references for reconciliation.
    public required Guid TransactionId { get; init; }
    public required decimal SettledAmount { get; init; }
    public SettlementStatus Status { get; set; }
    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class ReconciliationAlert
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required AlertType Type { get; init; }
    public Guid? TransactionId { get; init; }
    public Guid? SettlementRecordId { get; init; }
    public decimal? ExpectedAmount { get; init; }
    public decimal? SettledAmount { get; init; }
    public required string Message { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ResolvedAt { get; set; }
}

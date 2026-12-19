using LedgerPulse.Api.Domain;

namespace LedgerPulse.Api.Contracts;

public sealed record TransactionDto(Guid Id, string IdempotencyKey, string ExternalReferenceId,
    Guid DebitAccountId, Guid CreditAccountId, decimal Amount, DateTimeOffset CreatedAt);

public sealed record ReconciliationAlertDto(Guid Id, AlertType Type, Guid? TransactionId,
    decimal? ExpectedAmount, decimal? SettledAmount, string Message, DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt);

public sealed record SystemMetricsDto(int TransactionsPerSecond, decimal TotalVolume,
    long TotalTransactions, int OpenDiscrepancyCount);

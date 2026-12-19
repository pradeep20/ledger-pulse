using LedgerPulse.Api.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace LedgerPulse.Api.Hubs;

public interface ILedgerClient
{
    Task ReceiveTransaction(TransactionDto tx);
    Task ReceiveAlert(ReconciliationAlertDto alert);
    Task ReceiveMetrics(SystemMetricsDto metrics);
}

public sealed class LedgerHub : Hub<ILedgerClient> { }

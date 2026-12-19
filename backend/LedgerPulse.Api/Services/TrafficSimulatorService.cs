using LedgerPulse.Api.Contracts;
using LedgerPulse.Api.Domain;
using LedgerPulse.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Api.Services;

public sealed class TrafficSimulatorService(IDbContextFactory<LedgerDbContext> factory,
    LedgerService ledger, ReconciliationService reconciliation,
    ILogger<TrafficSimulatorService> logger) : BackgroundService
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private int running;
    public SimulatorStatus Status => new(Volatile.Read(ref running) != 0);
    public void Start() => Interlocked.Exchange(ref running, 1);

    public async Task Stop()
    {
        Interlocked.Exchange(ref running, 0);
        // Drain an in-flight transfer and its confirmation before acknowledging stop.
        await gate.WaitAsync();
        gate.Release();
    }

    private static TransferRequest Create(Guid from, Guid to, decimal amount) =>
        new(from, to, amount, $"sim-{Guid.NewGuid():N}");

    private Task<SettlementResponse> Confirm(TransactionDto tx, CancellationToken ct, decimal delta = 0m) =>
        reconciliation.ProcessAsync(new(tx.ExternalReferenceId, tx.Id, tx.Amount + delta), ct);

    private async Task<TransactionDto> Post(TransferRequest request, CancellationToken ct)
    {
        var result = await ledger.TransferAsync(request, ct);
        return result.Transaction ?? throw new InvalidOperationException(result.Error ?? result.Blocked?.Message);
    }

    private async Task<List<Account>> Accounts(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Accounts.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (!Status.IsRunning) continue;
            await gate.WaitAsync(stoppingToken);
            try
            {
                if (!Status.IsRunning) continue;
                var accounts = await Accounts(stoppingToken);
                var amount = Random.Shared.Next(100, 50001) / 100m;
                var funded = accounts.Where(a => a.Balance >= amount).ToArray();
                if (funded.Length == 0 || accounts.Count < 2) continue;
                var source = funded[Random.Shared.Next(funded.Length)];
                accounts.Remove(source);
                var destination = accounts[Random.Shared.Next(accounts.Count)];
                var tx = await Post(Create(source.Id, destination.Id, amount), stoppingToken);
                await Confirm(tx, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Simulated transfer or settlement failed");
            }
            finally { gate.Release(); }
        }
    }

    public async Task<ChaosResult> TriggerChaos(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var accounts = await Accounts(ct);
            var source = accounts.Where(a => !a.AllowOverdraft && a.Balance > 0)
                .MinBy(a => a.Balance);
            var clearing = accounts.Where(a => a != source).MaxBy(a => a.Balance);
            if (accounts.Count < 3 || source == null || clearing == null || clearing.Balance < 2m)
                throw new InvalidOperationException("Chaos requires funded demo accounts.");

            var receiver = accounts.First(a => a != source && a != clearing);
            var request = Create(clearing.Id, receiver.Id, 1m);
            var original = await Post(request, ct);
            var replay = await Post(request, ct);
            await Confirm(original, ct);
            await Confirm(original, ct);

            var mismatch = await Post(Create(clearing.Id, receiver.Id, 1m), ct);
            await Confirm(mismatch, ct, 0.01m);
            await reconciliation.ProcessAsync(new($"orphan-{Guid.NewGuid():N}", Guid.NewGuid(), 5m), ct);

            // Separate contexts contend for the same full balance. Restore winners
            // using new offsetting journal entries so the demo can be repeated.
            var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                ledger.TransferAsync(Create(source.Id, receiver.Id, source.Balance), CancellationToken.None)));
            foreach (var result in attempts)
            {
                if (result.Transaction is not { } debit) continue;
                var reversal = await Post(Create(receiver.Id, source.Id, debit.Amount), CancellationToken.None);
                await Confirm(debit, CancellationToken.None);
                await Confirm(reversal, CancellationToken.None);
            }
            return new(original.Id == replay.Id, attempts.Count(r => r.Transaction != null),
                attempts.Count(r => r.Blocked != null));
        }
        finally { gate.Release(); }
    }
}

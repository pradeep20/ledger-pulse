using LedgerPulse.Api.Contracts;
using LedgerPulse.Api.Domain;
using LedgerPulse.Api.Hubs;
using LedgerPulse.Api.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerPulse.Api.Services;

public sealed record TransferResult(TransactionDto? Transaction = null,
    ReconciliationAlertDto? Blocked = null, string? Error = null, int Status = 200);

public sealed class LedgerService(IDbContextFactory<LedgerDbContext> factory,
    IHubContext<LedgerHub, ILedgerClient> hub)
{
    internal const decimal MaxAmount = 99999999999999.9999m;
    internal static bool Fits(decimal amount) =>
        amount is >= -MaxAmount and <= MaxAmount && amount % 0.0001m == 0;

    public async Task<TransferResult> TransferAsync(TransferRequest request, CancellationToken ct)
    {
        var (source, destination, amount, key, reference) = request;
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
            return new(Error: "Provide an idempotency key of 1–100 characters.", Status: 400);

        await using var db = await factory.CreateDbContextAsync(ct);
        Task<JournalTransaction?> FindAsync() => db.JournalTransactions.AsNoTracking()
            .Include(t => t.Entries).SingleOrDefaultAsync(t => t.IdempotencyKey == key, ct);

        if (await FindAsync() is { } existing)
            return new(existing.ToDto());

        reference ??= key;
        if (source == destination || source == Guid.Empty || destination == Guid.Empty ||
            string.IsNullOrWhiteSpace(reference) || amount <= 0 || !Fits(amount))
            return new(Error: "Supply distinct accounts, a reference and a positive numeric(18,4) amount.", Status: 400);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        Guid[] ids = [source, destination];
        var accounts = await db.Accounts.FromSqlInterpolated($"""
            SELECT * FROM "Accounts" WHERE "Id" = ANY({ids}) ORDER BY "Id" ASC FOR UPDATE
            """).ToListAsync(ct);

        // A replay can wait behind the original transfer and see an exhausted balance.
        if (await FindAsync() is { } committed)
            return new(committed.ToDto());
        if (accounts.Count != 2)
            return new(Error: "Account not found.", Status: 404);

        var debit = accounts.Single(a => a.Id == source);
        var credit = accounts.Single(a => a.Id == destination);
        if (!debit.AllowOverdraft && debit.Balance < amount)
        {
            await transaction.RollbackAsync(ct);
            var alert = new ReconciliationAlert
            {
                Type = AlertType.BlockedRaceCondition,
                Message = $"Insufficient funds in {debit.Name} for transfer {key}.",
                ExpectedAmount = amount
            };
            db.ReconciliationAlerts.Add(alert);
            await db.SaveChangesAsync(ct);
            await hub.Clients.All.ReceiveAlert(alert.ToDto());
            return new(Blocked: alert.ToDto(), Status: 409);
        }

        if (!Fits(debit.Balance - amount) || !Fits(credit.Balance + amount))
            return new(Error: "Resulting balance exceeds numeric(18,4).", Status: 409);

        var now = DateTimeOffset.UtcNow;
        var journal = new JournalTransaction
        {
            Amount = amount, IdempotencyKey = key, ExternalReferenceId = reference,
            CreatedAt = now.AddTicks(-(now.Ticks % 10)),
            Entries =
            {
                new LedgerEntry { AccountId = source, Type = EntryType.Debit, Amount = amount },
                new LedgerEntry { AccountId = destination, Type = EntryType.Credit, Amount = amount }
            }
        };
        debit.Balance -= amount;
        credit.Balance += amount;
        db.JournalTransactions.Add(journal);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            if (await FindAsync() is { } winner)
                return new(winner.ToDto());
            return new(Error: "External reference already used.", Status: 409);
        }

        var dto = journal.ToDto();
        await hub.Clients.All.ReceiveTransaction(dto);
        return new(dto);
    }
}

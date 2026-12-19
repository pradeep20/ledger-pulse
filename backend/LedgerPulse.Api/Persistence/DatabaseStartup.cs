using LedgerPulse.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerPulse.Api.Persistence;

internal static class DatabaseStartup
{
    public static async Task InitializeAsync(IServiceProvider services, ILogger logger)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LedgerDbContext>();
            try
            {
                await db.Database.MigrateAsync();
                await using var transaction = await db.Database.BeginTransactionAsync();
                await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"Accounts\" IN SHARE ROW EXCLUSIVE MODE");
                if (!await db.Accounts.AnyAsync())
                {
                    db.Accounts.AddRange(
                        new Account { Name = "Treasury Clearing", Balance = 500000m, AllowOverdraft = true },
                        new Account { Name = "Merchant Settlement", Balance = 80000m },
                        new Account { Name = "Operating Reserve", Balance = 250000m },
                        new Account { Name = "Customer Escrow", Balance = 120000m },
                        new Account { Name = "FX Liquidity Pool", Balance = 300000m },
                        new Account { Name = "Fee Revenue", Balance = 45000m });
                    await db.SaveChangesAsync();
                }
                await transaction.CommitAsync();
                return;
            }
            catch (NpgsqlException ex) when (ex.IsTransient && attempt < 30)
            {
                logger.LogWarning(ex, "Waiting for PostgreSQL on attempt {Attempt}", attempt);
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }
}

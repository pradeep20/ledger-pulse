using LedgerPulse.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Api.Persistence;

public sealed class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalTransaction> JournalTransactions => Set<JournalTransaction>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<SettlementRecord> SettlementRecords => Set<SettlementRecord>();
    public DbSet<ReconciliationAlert> ReconciliationAlerts => Set<ReconciliationAlert>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<decimal>().HavePrecision(18, 4);
        builder.Properties<Enum>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Account>().ToTable(t =>
            t.HasCheckConstraint("CK_Account_Balance", "\"AllowOverdraft\" OR \"Balance\" >= 0"));

        var journal = model.Entity<JournalTransaction>();
        journal.Property(x => x.IdempotencyKey).HasMaxLength(100);
        journal.HasIndex(x => x.IdempotencyKey).IsUnique();
        journal.HasIndex(x => x.ExternalReferenceId).IsUnique();
        journal.HasMany(x => x.Entries).WithOne().HasForeignKey(x => x.TransactionId)
            .OnDelete(DeleteBehavior.Restrict);

        var entry = model.Entity<LedgerEntry>();
        entry.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict);
        entry.ToTable(t => t.HasCheckConstraint("CK_Entry_Positive", "\"Amount\" > 0"));

        model.Entity<SettlementRecord>().HasIndex(x => x.ExternalReferenceId);
        model.Entity<ReconciliationAlert>().HasOne<SettlementRecord>().WithMany()
            .HasForeignKey(x => x.SettlementRecordId).OnDelete(DeleteBehavior.Restrict);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateJournal();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        ValidateJournal();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ValidateJournal()
    {
        var changes = ChangeTracker.Entries().ToList();
        if (changes.Any(e => e.Entity is JournalTransaction or LedgerEntry &&
                             e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Journal records are immutable. Post a reversal.");

        var added = changes.Where(e => e.State == EntityState.Added).Select(e => e.Entity);
        var journals = added.OfType<JournalTransaction>().ToDictionary(t => t.Id);
        var entries = added.OfType<LedgerEntry>().ToLookup(e => e.TransactionId);
        if (entries.Any(group => !journals.ContainsKey(group.Key)))
            throw new InvalidOperationException("Entries require a new journal header.");

        foreach (var journal in journals.Values)
        {
            var rows = entries[journal.Id];
            if (journal.Amount <= 0 || rows.Any(e => !Enum.IsDefined(e.Type) ||
                    e.Amount <= 0 || e.Amount % 0.0001m != 0) ||
                rows.Where(e => e.Type == EntryType.Debit).Sum(e => e.Amount) != journal.Amount ||
                rows.Where(e => e.Type == EntryType.Credit).Sum(e => e.Amount) != journal.Amount)
                throw new InvalidOperationException("Debits and credits must equal the positive journal amount.");
        }
    }
}

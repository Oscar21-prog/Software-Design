using EBank.Accounting.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Accounting.Infrastructure;

public sealed class AccountingDbContext(DbContextOptions<AccountingDbContext> options) : DbContext(options)
{
    public DbSet<LedgerAccount> LedgerAccounts => Set<LedgerAccount>();
    public DbSet<PostingRule> PostingRules => Set<PostingRule>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<ReconciliationRun> ReconciliationRuns => Set<ReconciliationRun>();
    public DbSet<FlaggedTransaction> FlaggedTransactions => Set<FlaggedTransaction>();
    public DbSet<AccountingAuditEntry> AuditEntries => Set<AccountingAuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("accounting");

        modelBuilder.Entity<LedgerAccount>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Code).HasMaxLength(20).IsRequired();
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            b.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<PostingRule>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Code).HasMaxLength(60).IsRequired();
            b.Property(x => x.SourceType).HasMaxLength(40).IsRequired();
            b.HasIndex(x => x.Code).IsUnique();
            b.HasIndex(x => x.SourceType);
        });

        modelBuilder.Entity<LedgerEntry>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Debit).HasPrecision(18, 2);
            b.Property(x => x.Credit).HasPrecision(18, 2);
            b.HasIndex(x => x.TransactionId);
            b.HasIndex(x => x.LedgerAccountId);
            b.HasIndex(x => x.PostedAt);
        });

        modelBuilder.Entity<ReconciliationRun>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.TotalDebit).HasPrecision(18, 2);
            b.Property(x => x.TotalCredit).HasPrecision(18, 2);
            b.HasIndex(x => x.ReconciliationDate);
        });

        modelBuilder.Entity<FlaggedTransaction>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.AmountEur).HasPrecision(18, 2);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.HasIndex(x => x.ExternalTransactionId);
        });

        modelBuilder.Entity<AccountingAuditEntry>(b =>
        {
            b.HasKey(x => x.Id);
        });
    }
}

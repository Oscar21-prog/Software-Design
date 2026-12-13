using EBank.BuildingBlocks.Audit;
using EBank.BuildingBlocks.Events;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace EBank.Cbs.Infrastructure;

public sealed class CbsDbContext(DbContextOptions<CbsDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountSettings> AccountSettings => Set<AccountSettings>();
    public DbSet<AccountHold> Holds => Set<AccountHold>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<CustomerReplica> CustomerReplicas => Set<CustomerReplica>();
    public DbSet<OtpChallenge> OtpChallenges => Set<OtpChallenge>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<UserDevice> UserDevices => Set<UserDevice>();
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<AccountMandate> Mandates => Set<AccountMandate>();
    public DbSet<Beneficiary> Beneficiaries => Set<Beneficiary>();
    public DbSet<FxRate> FxRates => Set<FxRate>();
    public DbSet<EmployeeReplica> Employees => Set<EmployeeReplica>();
    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("cbs");

        modelBuilder.Entity<AccountMandate>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.AccountId, x.UserId }).IsUnique().HasFilter("\"RemovedAt\" IS NULL");
            b.HasIndex(x => x.UserId);
            b.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            // Stored as a comma-separated list, e.g. "VIEW,CREATE_PAYMENTS".
            b.Property(x => x.Permissions)
                .HasConversion(
                    v => string.Join(',', v),
                    v => v.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<MandatePermission>).ToList(),
                    new ValueComparer<List<MandatePermission>>(
                        (a, c) => a!.SequenceEqual(c!), v => v.Aggregate(0, (h, p) => HashCode.Combine(h, p)), v => v.ToList()))
                .HasMaxLength(100);
        });

        modelBuilder.Entity<Beneficiary>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CustomerId, x.Iban }).IsUnique();
            b.Property(x => x.Name).HasMaxLength(70);
            b.Property(x => x.Iban).HasMaxLength(34);
            b.Property(x => x.SwiftBic).HasMaxLength(11);
        });

        modelBuilder.Entity<FxRate>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.BaseCurrency, x.QuoteCurrency, x.ValidFrom }).IsUnique();
            b.Property(x => x.BaseCurrency).HasMaxLength(3);
            b.Property(x => x.QuoteCurrency).HasMaxLength(3);
            b.Property(x => x.Rate).HasPrecision(18, 6);
        });

        modelBuilder.Entity<EmployeeReplica>(b =>
        {
            b.HasKey(x => x.UserId);
            b.Property(x => x.FullName).HasMaxLength(100);
            b.Property(x => x.Role).HasMaxLength(20);
            b.HasData(DefaultEmployees.All);
        });

        modelBuilder.Entity<AuditLogEntry>(b =>
        {
            b.ToTable("audit_log");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.OccurredAt);
            b.Property(x => x.Module).HasMaxLength(20);
            b.Property(x => x.UserId).HasMaxLength(50);
            b.Property(x => x.Action).HasMaxLength(100);
        });

        modelBuilder.Entity<Account>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Iban).HasMaxLength(34).IsRequired();
            b.HasIndex(x => x.Iban).IsUnique();
            b.HasIndex(x => x.CustomerId);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Balance).HasPrecision(18, 2);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.ToTable(t => t.HasCheckConstraint("ck_account_balance_non_negative", "\"Balance\" >= 0"));
        });

        modelBuilder.Entity<AccountSettings>(b =>
        {
            b.HasKey(x => x.AccountId);
            b.Property(x => x.DailyLimit).HasPrecision(18, 2);
        });

        modelBuilder.Entity<AccountHold>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.AccountId, x.Status });
            b.HasIndex(x => x.TransactionId);
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.ReferenceType).HasConversion<string>().HasMaxLength(30);
        });

        modelBuilder.Entity<Transaction>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.AccountId);
            b.HasIndex(x => x.CompletedAt);
            b.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.CounterpartyName).HasMaxLength(70);
            b.Property(x => x.CounterpartyIban).HasMaxLength(34);
            b.Property(x => x.CounterpartyCountry).HasMaxLength(2);
            b.Property(x => x.IdempotencyKey).HasMaxLength(100);
        });

        modelBuilder.Entity<Payment>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CreatedById, x.IdempotencyKey }).IsUnique();
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.BeneficiaryName).HasMaxLength(70);
            b.Property(x => x.BeneficiaryIban).HasMaxLength(34);
            b.Property(x => x.BeneficiaryBic).HasMaxLength(11);
            b.Property(x => x.Purpose).HasMaxLength(140);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.Fee).HasPrecision(18, 2);
            b.Property(x => x.TotalDebit).HasPrecision(18, 2);
            b.Property(x => x.AmountEur).HasPrecision(18, 2);
            b.Property(x => x.FxRate).HasPrecision(18, 6);
            b.Property(x => x.IdempotencyKey).HasMaxLength(100);
            b.Property(x => x.RejectionReason).HasMaxLength(500);
            b.HasIndex(x => new { x.SourceAccountId, x.Status });
        });

        modelBuilder.Entity<CustomerReplica>(b =>
        {
            b.HasKey(x => x.CustomerId);
            b.Property(x => x.Status).HasMaxLength(20);
            b.Property(x => x.KycStatus).HasMaxLength(20);
        });

        modelBuilder.Entity<OtpChallenge>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.UserId, x.Purpose, x.CreatedAt });
            b.HasIndex(x => x.ScaTokenHash).IsUnique().HasFilter("\"ScaTokenHash\" IS NOT NULL");
            b.Property(x => x.Purpose).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.CodeHash).HasMaxLength(64);
            b.Property(x => x.ScaTokenHash).HasMaxLength(64);
        });

        modelBuilder.Entity<Session>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.RefreshTokenHash).IsUnique();
            b.Property(x => x.RefreshTokenHash).HasMaxLength(64);
        });

        modelBuilder.Entity<UserDevice>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.UserId, x.DeviceName }).IsUnique();
            b.Property(x => x.DeviceName).HasMaxLength(100);
        });

        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.ToTable("inbox");
            b.HasKey(x => new { x.EventId, x.ConsumerModule });
        });
    }
}

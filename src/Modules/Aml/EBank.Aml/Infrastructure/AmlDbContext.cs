using System.Text.Json;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace EBank.Aml.Infrastructure;

public sealed class AmlDbContext(DbContextOptions<AmlDbContext> options) : DbContext(options)
{
    private static readonly DateTimeOffset SeedTimestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public DbSet<AmlRule> Rules => Set<AmlRule>();
    public DbSet<HighRiskCountry> HighRiskCountries => Set<HighRiskCountry>();
    public DbSet<AmlConfig> Configs => Set<AmlConfig>();
    public DbSet<WatchlistEntry> WatchlistEntries => Set<WatchlistEntry>();

    public DbSet<AmlAlert> Alerts => Set<AmlAlert>();
    public DbSet<AmlCase> Cases => Set<AmlCase>();
    public DbSet<FiuReport> FiuReports => Set<FiuReport>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Employee> Employees => Set<Employee>();

    public DbSet<AmlTransaction> Transactions => Set<AmlTransaction>();
    public DbSet<AmlCustomer> Customers => Set<AmlCustomer>();

    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceAuditImmutability();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceAuditImmutability();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // AML-12 (spec §11.2, §11.7.2): AuditEntry records are append-only and cannot be changed or deleted.
    private void EnforceAuditImmutability()
    {
        var forbidden = ChangeTracker.Entries<AuditEntry>()
            .Any(e => e.State is EntityState.Modified or EntityState.Deleted);
        if (forbidden)
            throw new InvalidOperationException("AuditEntry records are append-only and cannot be modified or deleted (AML-12).");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("aml");

        var stringListComparer = new ValueComparer<List<string>>(
            (a, b) => a != null && b != null && a.SequenceEqual(b),
            v => v.Aggregate(0, (h, s) => HashCode.Combine(h, s.GetHashCode())),
            v => v.ToList());

        var guidListComparer = new ValueComparer<List<Guid>>(
            (a, b) => a != null && b != null && a.SequenceEqual(b),
            v => v.Aggregate(0, (h, g) => HashCode.Combine(h, g.GetHashCode())),
            v => v.ToList());

        modelBuilder.Entity<AmlRule>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Code).HasMaxLength(10).IsRequired();
            b.HasIndex(x => x.Code).IsUnique();
            b.Property(x => x.Name).HasMaxLength(100).IsRequired();
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Action).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Threshold).HasPrecision(18, 2);

            // Default rules (spec §11.7.1).
            b.HasData(
                new AmlRule
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111101"),
                    Code = "R1",
                    Name = "Large amount",
                    Type = RuleType.AMOUNT_THRESHOLD,
                    Threshold = 15000.00m,
                    Weight = 40,
                    Action = RuleAction.ALERT,
                    Active = true
                },
                new AmlRule
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111102"),
                    Code = "R2",
                    Name = "Structuring",
                    Type = RuleType.VELOCITY,
                    Threshold = 15000.00m,
                    PeriodHours = 24,
                    MinCount = 5,
                    Weight = 50,
                    Action = RuleAction.ALERT,
                    Active = true
                },
                new AmlRule
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111103"),
                    Code = "R3",
                    Name = "High-risk country",
                    Type = RuleType.HIGH_RISK_COUNTRY,
                    Weight = 70,
                    Action = RuleAction.HOLD,
                    Active = true
                });
        });

        modelBuilder.Entity<HighRiskCountry>(b =>
        {
            b.HasKey(x => x.CountryCode);
            b.Property(x => x.CountryCode).HasMaxLength(2).IsRequired();
            b.Property(x => x.Name).HasMaxLength(100).IsRequired();

            // Default high-risk countries (spec §11.7.1).
            b.HasData(
                new HighRiskCountry { CountryCode = "KP", Name = "North Korea", AddedAt = SeedTimestamp },
                new HighRiskCountry { CountryCode = "IR", Name = "Iran", AddedAt = SeedTimestamp });
        });

        modelBuilder.Entity<AmlConfig>(b =>
        {
            b.HasKey(x => x.Key);
            b.Property(x => x.Key).HasMaxLength(100).IsRequired();
            b.Property(x => x.Value).HasMaxLength(100).IsRequired();

            // Default configuration (spec §11.7.1).
            b.HasData(
                new AmlConfig { Key = "holdScore", Value = "70" },
                new AmlConfig { Key = "maxScore", Value = "100" },
                new AmlConfig { Key = "riskFactor.LOW", Value = "1.0" },
                new AmlConfig { Key = "riskFactor.MEDIUM", Value = "1.5" },
                new AmlConfig { Key = "riskFactor.HIGH", Value = "2.0" },
                new AmlConfig { Key = "historyDays", Value = "90" },
                new AmlConfig { Key = "fiuTimeoutSec", Value = "10" },
                new AmlConfig { Key = "unreferencedTransactionDays", Value = "90" });
        });

        modelBuilder.Entity<WatchlistEntry>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ListType).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.IdentificationCode).HasMaxLength(50);
            b.Property(x => x.CountryCode).HasMaxLength(2);
            b.Property(x => x.Source).HasMaxLength(50).IsRequired();

            // Default test watchlist entries (spec §11.7.1).
            b.HasData(
                new WatchlistEntry
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222201"),
                    ListType = WatchlistType.SANCTIONS,
                    Name = "SANCTIONS TEST PERSON",
                    BirthDate = new DateOnly(1970, 1, 1),
                    CountryCode = "KP",
                    Source = "DEFAULT"
                },
                new WatchlistEntry
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222202"),
                    ListType = WatchlistType.SANCTIONS,
                    Name = "SANCTIONS TEST COMPANY LTD",
                    IdentificationCode = "TEST-0001",
                    CountryCode = "IR",
                    Source = "DEFAULT"
                },
                new WatchlistEntry
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222203"),
                    ListType = WatchlistType.PEP,
                    Name = "PEP TEST PERSON",
                    BirthDate = new DateOnly(1965, 5, 5),
                    CountryCode = "LT",
                    Source = "DEFAULT"
                });
        });

        modelBuilder.Entity<AmlAlert>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.ReferenceId).IsUnique();
            b.HasIndex(x => new { x.CustomerId, x.Status, x.Held });
            b.HasIndex(x => new { x.Status, x.RiskScore });
            b.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Reason).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.RuleCodes)
                .HasConversion(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
                .Metadata.SetValueComparer(stringListComparer);
        });

        modelBuilder.Entity<AmlCase>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CustomerId, x.Status });
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Comment).HasMaxLength(2000);
            b.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<FiuReport>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CaseId).IsUnique();
            b.Property(x => x.Reason).HasMaxLength(2000).IsRequired();
            b.Property(x => x.FiuReference).HasMaxLength(100).IsRequired();
            b.Property(x => x.RelatedTransactionIds)
                .HasConversion(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => JsonSerializer.Deserialize<List<Guid>>(v, (JsonSerializerOptions?)null) ?? new List<Guid>())
                .Metadata.SetValueComparer(guidListComparer);
        });

        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.EntityType, x.EntityId, x.CreatedAt });
            b.Property(x => x.Action).HasMaxLength(50).IsRequired();
            b.Property(x => x.EntityType).HasMaxLength(50).IsRequired();
        });

        modelBuilder.Entity<Employee>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.UserId).IsUnique();
            b.Property(x => x.Role).HasConversion<string>().HasMaxLength(30);

            // Default bank employees aligned with CBS EmployeeReplica & CRM (decision D-021, spec §11.7.2).
            b.HasData(DefaultAmlEmployees.All);
        });

        modelBuilder.Entity<AmlTransaction>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CustomerId, x.Direction, x.Status, x.CreatedAt });
            b.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Direction).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.AmountEur).HasPrecision(18, 2);
            b.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            b.Property(x => x.CounterpartyName).HasMaxLength(200);
            b.Property(x => x.CounterpartyIban).HasMaxLength(34);
            b.Property(x => x.CounterpartyCountry).HasMaxLength(2);
        });

        modelBuilder.Entity<AmlCustomer>(b =>
        {
            b.HasKey(x => x.CustomerId);
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.IdentificationCode).HasMaxLength(50).IsRequired();
            b.Property(x => x.KycRiskLevel).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.KycStatus).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.ToTable("inbox");
            b.HasKey(x => new { x.EventId, x.ConsumerModule });
        });

        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable("outbox");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.ProcessedAt);
            b.Property(x => x.EventType).HasMaxLength(100).IsRequired();
            b.Property(x => x.Source).HasMaxLength(50).IsRequired();
        });
    }
}

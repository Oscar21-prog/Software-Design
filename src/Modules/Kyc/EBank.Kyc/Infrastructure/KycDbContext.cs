using EBank.BuildingBlocks.Events;
using EBank.Kyc.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Kyc.Infrastructure;

public sealed class KycDbContext(DbContextOptions<KycDbContext> options) : DbContext(options)
{
    public DbSet<KycCase> KycCases => Set<KycCase>();
    public DbSet<SubjectSnapshot> SubjectSnapshots => Set<SubjectSnapshot>();
    public DbSet<SnapshotParty> SnapshotParties => Set<SnapshotParty>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<VerificationCheck> VerificationChecks => Set<VerificationCheck>();
    public DbSet<ReviewDecision> ReviewDecisions => Set<ReviewDecision>();
    public DbSet<InformationRequest> InformationRequests => Set<InformationRequest>();
    public DbSet<KycAuditEvent> AuditEvents => Set<KycAuditEvent>();
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("kyc");

        modelBuilder.Entity<KycCase>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CustomerId);
            b.HasIndex(x => x.Status);
            b.Property(x => x.SubjectType).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.CaseType).HasConversion<string>().HasMaxLength(25);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.RiskLevel).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<SubjectSnapshot>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CustomerId, x.Version });
            b.Property(x => x.SubjectType).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.DisplayName).HasMaxLength(200);
            b.Property(x => x.PersonalCode).HasMaxLength(30);
            b.Property(x => x.Nationality).HasMaxLength(2);
            b.Property(x => x.ResidenceCountry).HasMaxLength(2);
            b.Property(x => x.RegistrationNumber).HasMaxLength(50);
            b.Property(x => x.RegistrationCountry).HasMaxLength(2);
        });

        modelBuilder.Entity<SnapshotParty>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.SnapshotId);
            b.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Name).HasMaxLength(150);
            b.Property(x => x.PersonalCode).HasMaxLength(30);
            b.Property(x => x.Country).HasMaxLength(2);
            b.Property(x => x.SharePercent).HasPrecision(5, 2);
        });

        modelBuilder.Entity<Document>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CaseId);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.FileName).HasMaxLength(255);
            b.Property(x => x.ContentType).HasMaxLength(100);
            b.Property(x => x.StorageRef).HasMaxLength(255);
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.Property(x => x.RejectionReason).HasMaxLength(100);
        });

        modelBuilder.Entity<VerificationCheck>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CaseId);
            b.HasIndex(x => x.ExternalRef);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Result).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.ExternalRef).HasMaxLength(100);
            b.Property(x => x.ClearComment).HasMaxLength(1000);
        });

        modelBuilder.Entity<ReviewDecision>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CaseId);
            b.Property(x => x.Decision).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.RejectReason).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.Comment).HasMaxLength(1000);
        });

        modelBuilder.Entity<InformationRequest>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CaseId);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.DocumentTypesCsv).HasMaxLength(255);
            b.Property(x => x.Message).HasMaxLength(1000);
        });

        modelBuilder.Entity<KycAuditEvent>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CaseId);
            b.Property(x => x.ActorType).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Actor).HasMaxLength(100);
            b.Property(x => x.Action).HasMaxLength(100);
        });

        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.HasKey(x => new { x.EventId, x.ConsumerModule });
        });

        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.ProcessedAt);
        });
    }
}

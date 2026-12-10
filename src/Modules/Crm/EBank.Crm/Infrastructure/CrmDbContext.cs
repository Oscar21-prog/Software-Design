using EBank.BuildingBlocks.Events;
using EBank.Crm.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Infrastructure;

public sealed class CrmDbContext(DbContextOptions<CrmDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<PersonProfile> PersonProfiles => Set<PersonProfile>();
    public DbSet<CompanyProfile> CompanyProfiles => Set<CompanyProfile>();
    public DbSet<Representative> Representatives => Set<Representative>();
    public DbSet<BeneficialOwner> BeneficialOwners => Set<BeneficialOwner>();
    public DbSet<DataRequest> DataRequests => Set<DataRequest>();
    public DbSet<CustomerNote> CustomerNotes => Set<CustomerNote>();
    public DbSet<Address> Addresses => Set<Address>();
    public DbSet<Consent> Consents => Set<Consent>();
    public DbSet<RegistrationSession> RegistrationSessions => Set<RegistrationSession>();
    public DbSet<CustomerChangeLog> CustomerChangeLogs => Set<CustomerChangeLog>();
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("crm");

        modelBuilder.Entity<User>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Email).HasMaxLength(255).IsRequired();
            b.HasIndex(x => x.Email).IsUnique();
            b.Property(x => x.PasswordHash).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<Customer>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.UserId);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.StatusBeforeBlock).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.KycStatus).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.RiskLevel).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.StatusReason).HasConversion<string>().HasMaxLength(30);
            b.Property(x => x.DisplayName).HasMaxLength(150);
            b.Property(x => x.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<PersonProfile>(b =>
        {
            b.HasKey(x => x.CustomerId);
            b.Property(x => x.FirstName).HasMaxLength(50).IsRequired();
            b.Property(x => x.LastName).HasMaxLength(50).IsRequired();
            b.Property(x => x.PersonalCode).HasMaxLength(20);
            b.HasIndex(x => x.PersonalCode).IsUnique().HasFilter("\"PersonalCode\" IS NOT NULL");
            b.Property(x => x.Phone).HasMaxLength(30).IsRequired();
            b.Property(x => x.Language).HasConversion<string>().HasMaxLength(10);
            b.Property(x => x.Nationality).HasMaxLength(2);
            b.Property(x => x.ResidenceCountry).HasMaxLength(2);
        });

        modelBuilder.Entity<Address>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CustomerId);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Street).HasMaxLength(100);
            b.Property(x => x.City).HasMaxLength(50);
            b.Property(x => x.PostalCode).HasMaxLength(20);
            b.Property(x => x.Country).HasMaxLength(2);
        });

        modelBuilder.Entity<Consent>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CustomerId, x.Purpose });
            b.Property(x => x.Purpose).HasConversion<string>().HasMaxLength(30);
        });

        modelBuilder.Entity<RegistrationSession>(b =>
        {
            b.HasKey(x => x.Token);
            b.HasIndex(x => x.UserId);
        });

        modelBuilder.Entity<CustomerChangeLog>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CustomerId);
            b.Property(x => x.ChangeType).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.ActorType).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Field).HasMaxLength(50);
            b.Property(x => x.Actor).HasMaxLength(100);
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

        modelBuilder.Entity<CompanyProfile>(b =>
        {
            b.HasKey(x => x.CustomerId);
            b.Property(x => x.LegalName).HasMaxLength(200).IsRequired();
            b.Property(x => x.RegistrationNumber).HasMaxLength(50).IsRequired();
            b.Property(x => x.RegistrationCountry).HasMaxLength(2).IsRequired();
            b.Property(x => x.LegalForm).HasMaxLength(50).IsRequired();
            b.HasIndex(x => new { x.RegistrationNumber, x.RegistrationCountry }).IsUnique();
        });

        modelBuilder.Entity<Representative>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CompanyCustomerId);
            b.HasIndex(x => x.PersonCustomerId);
            b.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<BeneficialOwner>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CompanyCustomerId);
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.PersonalCode).HasMaxLength(20);
            b.Property(x => x.Country).HasMaxLength(2).IsRequired();
            b.Property(x => x.SharePercent).HasPrecision(5, 2);
        });

        modelBuilder.Entity<DataRequest>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CustomerId);
            b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(x => x.Reason).HasMaxLength(100);
            b.Property(x => x.FileRef).HasMaxLength(255);
        });

        modelBuilder.Entity<CustomerNote>(b =>
        {
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.CustomerId);
            b.Property(x => x.Author).HasMaxLength(100).IsRequired();
            b.Property(x => x.Text).HasMaxLength(2000).IsRequired();
        });
    }
}


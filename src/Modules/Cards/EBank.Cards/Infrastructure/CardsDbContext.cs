using EBank.Cards.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Cards.Infrastructure;

public sealed class CardsDbContext(DbContextOptions<CardsDbContext> options) : DbContext(options)
{
    public DbSet<Card> Cards => Set<Card>();
    public DbSet<CardLimit> CardLimits => Set<CardLimit>();
    public DbSet<CardOrder> CardOrders => Set<CardOrder>();
    public DbSet<CardAuthorization> CardAuthorizations => Set<CardAuthorization>();
    public DbSet<CardRepayment> CardRepayments => Set<CardRepayment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("cards");

        modelBuilder.Entity<Card>(entity =>
        {
            entity.HasKey(card => card.Id);
            entity.Property(card => card.PanEncrypted).IsRequired();
            entity.Property(card => card.PanHash).IsRequired();
            entity.Property(card => card.Last4).HasMaxLength(4).IsRequired();
            entity.Property(card => card.Type).HasConversion<string>();
            entity.Property(card => card.Status).HasConversion<string>();
            entity.Property(card => card.ExpiresAt).IsRequired();
            entity.HasIndex(card => card.PanHash).IsUnique();
            entity.HasOne(card => card.Limit).WithOne(limit => limit.Card)
                .HasForeignKey<CardLimit>(limit => limit.CardId);
        });

        modelBuilder.Entity<CardLimit>(entity =>
        {
            entity.HasKey(limit => limit.CardId);
            entity.Property(limit => limit.PerTransactionAmount).HasPrecision(18, 2);
            entity.Property(limit => limit.DailyAmount).HasPrecision(18, 2);
        });

        modelBuilder.Entity<Card>(entity =>
        {
            entity.Property(card => card.CreditLimit).HasPrecision(18, 2);
            entity.Property(card => card.OutstandingAmount).HasPrecision(18, 2);
            entity.Property(card => card.PendingAmount).HasPrecision(18, 2);
        });

        modelBuilder.Entity<CardAuthorization>(entity =>
        {
            entity.HasKey(authorization => authorization.Id);
            entity.Property(authorization => authorization.NetworkRequestId).HasMaxLength(200).IsRequired();
            entity.HasIndex(authorization => authorization.NetworkRequestId).IsUnique();
            entity.Property(authorization => authorization.Amount).HasPrecision(18, 2);
            entity.Property(authorization => authorization.FinalAmount).HasPrecision(18, 2);
            entity.Property(authorization => authorization.Status).HasConversion<string>();
            entity.Property(authorization => authorization.MerchantName).HasMaxLength(200).IsRequired();
            entity.Property(authorization => authorization.MerchantCountry).HasMaxLength(2).IsRequired();
        });

        modelBuilder.Entity<CardRepayment>(entity =>
        {
            entity.HasKey(repayment => repayment.Id);
            entity.Property(repayment => repayment.Amount).HasPrecision(18, 2);
            entity.Property(repayment => repayment.Status).HasConversion<string>();
            entity.Property(repayment => repayment.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.HasIndex(repayment => new { repayment.CustomerId, repayment.IdempotencyKey }).IsUnique();
            entity.HasIndex(repayment => new { repayment.CardId, repayment.Id });
        });

        modelBuilder.Entity<CardOrder>(entity =>
        {
            entity.HasKey(order => order.Id);
            entity.Property(order => order.IdempotencyKey).HasMaxLength(200).IsRequired();
            entity.Property(order => order.Status).HasConversion<string>();
            entity.HasIndex(order => new { order.CustomerId, order.IdempotencyKey }).IsUnique();
            entity.HasOne<Card>().WithMany().HasForeignKey(order => order.CardId);
        });
    }
}

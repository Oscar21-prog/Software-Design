using EBank.Cards.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Cards.Infrastructure;

public sealed class CardsDbContext(DbContextOptions<CardsDbContext> options) : DbContext(options)
{
    public DbSet<Card> Cards => Set<Card>();
    public DbSet<CardLimit> CardLimits => Set<CardLimit>();
    public DbSet<CardOrder> CardOrders => Set<CardOrder>();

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

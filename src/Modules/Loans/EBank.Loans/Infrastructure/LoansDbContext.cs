using EBank.Loans.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Loans.Infrastructure;

public sealed class LoansDbContext(DbContextOptions<LoansDbContext> options) : DbContext(options)
{
    public DbSet<LoanApplication> LoanApplications => Set<LoanApplication>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("loans");
        modelBuilder.Entity<LoanApplication>(entity =>
        {
            entity.HasKey(application => application.Id);
            entity.Property(application => application.Amount).HasPrecision(18, 2);
            entity.Property(application => application.MonthlyIncome).HasPrecision(18, 2);
            entity.Property(application => application.Purpose).HasConversion<string>();
            entity.Property(application => application.Status).HasConversion<string>();
            entity.Property(application => application.RejectionReason).HasMaxLength(500);
        });
    }
}

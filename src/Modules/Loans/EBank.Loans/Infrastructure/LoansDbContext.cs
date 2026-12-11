using EBank.Loans.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Loans.Infrastructure;

public sealed class LoansDbContext(DbContextOptions<LoansDbContext> options) : DbContext(options)
{
    public DbSet<LoanApplication> LoanApplications => Set<LoanApplication>();
    public DbSet<Loan> Loans => Set<Loan>();
    public DbSet<LoanInstallment> LoanInstallments => Set<LoanInstallment>();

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
            entity.Property(application => application.Amount).HasPrecision(18, 2);
            entity.Property(application => application.OfferedAmount).HasPrecision(18, 2);
            entity.Property(application => application.InterestRate).HasPrecision(18, 2);
            entity.Property(application => application.NewPaymentEstimate).HasPrecision(18, 2);
            entity.Property(application => application.ExistingMonthlyPayments).HasPrecision(18, 2);
            entity.Property(application => application.PaymentToIncomeRatio).HasPrecision(18, 6);
            entity.Property(application => application.LoanStatus).HasConversion<string>();
        });

        modelBuilder.Entity<Loan>(entity =>
        {
            entity.HasKey(loan => loan.Id);
            entity.Property(loan => loan.PrincipalAmount).HasPrecision(18, 2);
            entity.Property(loan => loan.RemainingPrincipal).HasPrecision(18, 2);
            entity.Property(loan => loan.InterestRate).HasPrecision(18, 2);
            entity.Property(loan => loan.Status).HasConversion<string>();
        });

        modelBuilder.Entity<LoanInstallment>(entity =>
        {
            entity.HasKey(installment => installment.Id);
            entity.Property(installment => installment.PrincipalAmount).HasPrecision(18, 2);
            entity.Property(installment => installment.InterestAmount).HasPrecision(18, 2);
            entity.Property(installment => installment.TotalAmount).HasPrecision(18, 2);
            entity.Property(installment => installment.Paid);
            entity.Property(installment => installment.Missed);
        });
    }
}

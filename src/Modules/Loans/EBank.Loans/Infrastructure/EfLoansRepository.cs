using EBank.Loans.Application;
using EBank.Loans.Domain;
using EBank.Loans.Contracts.Enums;
using Microsoft.EntityFrameworkCore;

namespace EBank.Loans.Infrastructure;

public sealed class EfLoansRepository(LoansDbContext db) : ILoansRepository
{
    public void Add(LoanApplication application) => db.LoanApplications.Add(application);
    public void Add(Loan loan) => db.Loans.Add(loan);
    public void AddRange(IEnumerable<LoanInstallment> installments) => db.LoanInstallments.AddRange(installments);
    public Task<LoanApplication?> GetApplicationAsync(Guid applicationId, CancellationToken ct = default) =>
        db.LoanApplications.SingleOrDefaultAsync(application => application.Id == applicationId, ct);
    public async Task<IReadOnlyList<LoanApplication>> ListApplicationsAsync(LoanApplicationStatus? status, CancellationToken ct = default) =>
        await db.LoanApplications
            .Where(application => status == null || application.Status == status)
            .OrderBy(application => application.CreatedAt)
            .ToListAsync(ct);
    public async Task<IReadOnlyList<LoanApplication>> ListApplicationsForCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        await db.LoanApplications.Where(application => application.CustomerId == customerId).ToListAsync(ct);
    public async Task<IReadOnlyList<Loan>> ListLoansForCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        await db.Loans.Where(loan => loan.CustomerId == customerId).ToListAsync(ct);
    public Task<Loan?> GetLoanAsync(Guid loanId, CancellationToken ct = default) =>
        db.Loans.SingleOrDefaultAsync(loan => loan.Id == loanId, ct);
    public async Task<IReadOnlyList<LoanInstallment>> GetScheduleAsync(Guid loanId, CancellationToken ct = default) =>
        await db.LoanInstallments.Where(installment => installment.LoanId == loanId)
            .OrderBy(installment => installment.InstallmentNumber).ToListAsync(ct);
    public async Task<decimal> GetExistingMonthlyPaymentsAsync(Guid customerId, CancellationToken ct = default)
    {
        var loans = await db.Loans
            .Where(loan => loan.CustomerId == customerId && loan.Status == LoanStatus.DISBURSED)
            .ToListAsync(ct);
        decimal total = 0m;
        foreach (var loan in loans)
        {
            var next = await db.LoanInstallments
                .Where(installment => installment.LoanId == loan.Id && !installment.Paid)
                .OrderBy(installment => installment.InstallmentNumber)
                .FirstOrDefaultAsync(ct);
            if (next is not null)
                total += next.TotalAmount;
        }
        return total;
    }

    public async Task<IReadOnlyList<LoanInstallment>> GetCollectionCandidatesAsync(DateOnly today, CancellationToken ct = default) =>
        await db.LoanInstallments
            .Where(installment => !installment.Paid && installment.DueDate <= today)
            .ToListAsync(ct);

    public async Task<Loan?> GetLoanByInstallmentAsync(Guid installmentId, CancellationToken ct = default)
    {
        var installment = await db.LoanInstallments
            .SingleOrDefaultAsync(item => item.Id == installmentId, ct);
        if (installment is null) return null;
        return await db.Loans.SingleOrDefaultAsync(loan => loan.Id == installment.LoanId, ct);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}

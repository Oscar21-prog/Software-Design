using EBank.Loans.Domain;
using EBank.Loans.Contracts.Enums;

namespace EBank.Loans.Application;

public interface ILoansRepository
{
    void Add(LoanApplication application);
    void Add(Loan loan);
    void AddRange(IEnumerable<LoanInstallment> installments);
    Task<LoanApplication?> GetApplicationAsync(Guid applicationId, CancellationToken ct = default);
    Task<IReadOnlyList<LoanApplication>> ListApplicationsAsync(LoanApplicationStatus? status, CancellationToken ct = default);
    Task<IReadOnlyList<LoanApplication>> ListApplicationsForCustomerAsync(Guid customerId, CancellationToken ct = default);
    Task<IReadOnlyList<Loan>> ListLoansForCustomerAsync(Guid customerId, CancellationToken ct = default);
    Task<Loan?> GetLoanAsync(Guid loanId, CancellationToken ct = default);
    Task<IReadOnlyList<LoanInstallment>> GetScheduleAsync(Guid loanId, CancellationToken ct = default);
    Task<decimal> GetExistingMonthlyPaymentsAsync(Guid customerId, CancellationToken ct = default);
    Task<IReadOnlyList<LoanInstallment>> GetCollectionCandidatesAsync(DateOnly today, CancellationToken ct = default);
    Task<Loan?> GetLoanByInstallmentAsync(Guid installmentId, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

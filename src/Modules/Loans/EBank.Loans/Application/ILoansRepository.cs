using EBank.Loans.Domain;

namespace EBank.Loans.Application;

public interface ILoansRepository
{
    void Add(LoanApplication application);
    Task SaveChangesAsync(CancellationToken ct = default);
}

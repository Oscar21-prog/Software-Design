using EBank.Loans.Application;
using EBank.Loans.Domain;

namespace EBank.Loans.Infrastructure;

public sealed class EfLoansRepository(LoansDbContext db) : ILoansRepository
{
    public void Add(LoanApplication application) => db.LoanApplications.Add(application);

    public Task SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}

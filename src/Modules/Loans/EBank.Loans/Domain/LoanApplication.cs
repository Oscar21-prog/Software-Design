using EBank.Loans.Contracts.Enums;

namespace EBank.Loans.Domain;

public sealed class LoanApplication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid AccountId { get; set; }
    public decimal Amount { get; set; }
    public int TermMonths { get; set; }
    public decimal MonthlyIncome { get; set; }
    public LoanPurpose Purpose { get; set; }
    public LoanApplicationStatus Status { get; set; } = LoanApplicationStatus.PENDING_REVIEW;
    public string? RejectionReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

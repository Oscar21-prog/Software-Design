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
    public int? CreditScore { get; set; }
    public decimal? NewPaymentEstimate { get; set; }
    public decimal? ExistingMonthlyPayments { get; set; }
    public decimal? PaymentToIncomeRatio { get; set; }
    public Guid? OfferId { get; set; }
    public decimal? OfferedAmount { get; set; }
    public decimal? InterestRate { get; set; }
    public int? OfferedTermMonths { get; set; }
    public Guid? LoanId { get; set; }
    public LoanStatus? LoanStatus { get; set; }
    public DateTimeOffset? DisbursedAt { get; set; }
}

public sealed class Loan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid ApplicationId { get; set; }
    public Guid AccountId { get; set; }
    public decimal PrincipalAmount { get; set; }
    public decimal RemainingPrincipal { get; set; }
    public decimal InterestRate { get; set; }
    public int TermMonths { get; set; }
    public LoanStatus Status { get; set; } = LoanStatus.APPROVED;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class LoanInstallment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LoanId { get; set; }
    public int InstallmentNumber { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal PrincipalAmount { get; set; }
    public decimal InterestAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public bool Paid { get; set; }
    public bool Missed { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
}

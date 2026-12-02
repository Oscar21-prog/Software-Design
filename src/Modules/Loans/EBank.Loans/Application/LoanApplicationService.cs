using System.Globalization;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using EBank.Loans.Contracts.Enums;
using EBank.Loans.Domain;

namespace EBank.Loans.Application;

public sealed class LoanApplicationService(
    ILoansRepository repository,
    ICrmInternalApi crm,
    ICbsInternalApi cbs,
    IClock clock)
{
    public async Task<LoanApplicationView> SubmitAsync(
        Guid customerId,
        SubmitLoanApplicationRequest request,
        CancellationToken ct = default)
    {
        ValidateRequest(request);

        var customer = await crm.GetCustomerByIdAsync(customerId, ct)
            ?? throw LoansErrors.CustomerNotEligible();
        if (customer.Status != CustomerStatus.ACTIVE || customer.KycStatus != KycStatus.APPROVED)
            throw LoansErrors.CustomerNotEligible();

        var account = await cbs.GetAccountAsync(request.AccountId, ct)
            ?? throw LoansErrors.AccountNotFound();
        if (account.CustomerId != customerId)
            throw LoansErrors.AccountNotOpen();
        if (account.Status != AccountStatus.OPEN || account.Currency != "EUR")
            throw LoansErrors.AccountNotOpen();

        var application = new LoanApplication
        {
            CustomerId = customerId,
            AccountId = request.AccountId,
            Amount = request.Amount,
            TermMonths = request.TermMonths,
            MonthlyIncome = request.Income,
            Purpose = request.Purpose,
            Status = request.Income == 0m
                ? LoanApplicationStatus.REJECTED
                : LoanApplicationStatus.PENDING_REVIEW,
            RejectionReason = request.Income == 0m ? "Monthly income must be greater than zero." : null,
            CreatedAt = clock.UtcNow
        };

        repository.Add(application);
        await repository.SaveChangesAsync(ct);
        return LoanApplicationView.From(application);
    }

    private static void ValidateRequest(SubmitLoanApplicationRequest request)
    {
        if (request.Amount < 500m || request.Amount > 100_000m)
            throw LoansErrors.Validation("Loan amount must be between 500.00 and 100000.00 EUR.");
        if (decimal.Round(request.Amount, 2) != request.Amount)
            throw LoansErrors.Validation("Loan amount supports at most two decimal places.");
        if (request.TermMonths < 6 || request.TermMonths > 120)
            throw LoansErrors.Validation("Loan term must be between 6 and 120 months.");
        if (request.Income < 0m)
            throw LoansErrors.Validation("Monthly income cannot be negative.");
        if (request.Income > 9_999_999_999_999_999.99m || decimal.Round(request.Income, 2) != request.Income)
            throw LoansErrors.Validation("Monthly income must fit numeric(18,2).");
        if (request.AccountId == Guid.Empty)
            throw LoansErrors.Validation("A payout account is required.");
        if (!Enum.IsDefined(request.Purpose))
            throw LoansErrors.Validation("A valid loan purpose is required.");
    }
}

public sealed record SubmitLoanApplicationRequest(
    decimal Amount,
    int TermMonths,
    decimal Income,
    LoanPurpose Purpose,
    Guid AccountId);

public sealed record LoanApplicationView(
    Guid Id,
    Guid CustomerId,
    Guid AccountId,
    string Amount,
    int TermMonths,
    string Income,
    LoanPurpose Purpose,
    LoanApplicationStatus Status,
    string? RejectionReason,
    DateTimeOffset CreatedAt)
{
    public static LoanApplicationView From(LoanApplication application) => new(
        application.Id,
        application.CustomerId,
        application.AccountId,
        application.Amount.ToString("F2", CultureInfo.InvariantCulture),
        application.TermMonths,
        application.MonthlyIncome.ToString("F2", CultureInfo.InvariantCulture),
        application.Purpose,
        application.Status,
        application.RejectionReason,
        application.CreatedAt);
}

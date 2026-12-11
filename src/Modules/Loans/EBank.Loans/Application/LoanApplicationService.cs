using System.Globalization;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using EBank.Loans.Contracts.Enums;
using EBank.Loans.Contracts.Internal;
using EBank.Loans.Domain;
using EBank.BuildingBlocks.Events;
using EBank.Loans.Contracts.Events;

namespace EBank.Loans.Application;

public sealed class LoanApplicationService(
    ILoansRepository repository,
    ICrmInternalApi crm,
    ICbsInternalApi cbs,
    IClock clock,
    IEventBus eventBus) : ILoansInternalApi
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
            Status = LoanApplicationStatus.PENDING_REVIEW,
            RejectionReason = null,
            CreatedAt = clock.UtcNow
        };

        if (request.Income == 0m)
        {
            application.Status = LoanApplicationStatus.REJECTED;
            application.RejectionReason = "Monthly income must be greater than zero.";
        }
        else
        {
            var newPayment = request.Amount / request.TermMonths;
            var existingPayments = await repository.GetExistingMonthlyPaymentsAsync(customerId, ct);
            var ratio = (newPayment + existingPayments) / request.Income;
            var score = 800 - (int)Math.Round(1000m * ratio, MidpointRounding.AwayFromZero);
            score = Math.Clamp(score, 300, 850);
            application.CreditScore = score;
            application.NewPaymentEstimate = decimal.Round(newPayment, 2);
            application.ExistingMonthlyPayments = decimal.Round(existingPayments, 2);
            application.PaymentToIncomeRatio = decimal.Round(ratio, 6);
            if (score < 400)
            {
                application.Status = LoanApplicationStatus.REJECTED;
                application.RejectionReason = "Credit score is below 400.";
            }
            else if (score > 700)
            {
                application.Status = LoanApplicationStatus.APPROVED;
                application.OfferedAmount = request.Amount;
                application.OfferedTermMonths = request.TermMonths;
                application.InterestRate = 5m;
            }
        }

        repository.Add(application);
        await repository.SaveChangesAsync(ct);
        return LoanApplicationView.From(application);
    }

    public async Task<LoanApplicationView?> GetApplicationAsync(Guid customerId, Guid applicationId, CancellationToken ct = default)
    {
        var application = await repository.GetApplicationAsync(applicationId, ct);
        return application?.CustomerId == customerId ? LoanApplicationView.From(application) : null;
    }

    public async Task<IReadOnlyList<LoanApplicationView>> ListPendingAsync(CancellationToken ct = default)
    {
        var applications = await repository.ListApplicationsAsync(LoanApplicationStatus.PENDING_REVIEW, ct);
        return applications.Select(LoanApplicationView.From).ToArray();
    }

    public async Task<LoanApplicationView> ApproveAsync(
        Guid applicationId,
        decimal offeredAmount,
        decimal interestRate,
        int termMonths,
        CancellationToken ct = default)
    {
        var application = await repository.GetApplicationAsync(applicationId, ct)
            ?? throw LoansErrors.ApplicationNotFound();
        if (application.Status != LoanApplicationStatus.PENDING_REVIEW)
            throw LoansErrors.InvalidState();
        if (offeredAmount < 500m || offeredAmount > 100_000m || termMonths < 6 || termMonths > 120)
            throw LoansErrors.Validation("The offered amount or term is invalid.");
        application.Status = LoanApplicationStatus.APPROVED;
        application.OfferedAmount = offeredAmount;
        application.InterestRate = interestRate;
        application.OfferedTermMonths = termMonths;
        await repository.SaveChangesAsync(ct);
        return LoanApplicationView.From(application);
    }

    public async Task<LoanApplicationView> RejectAsync(Guid applicationId, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw LoansErrors.CommentRequired();
        var application = await repository.GetApplicationAsync(applicationId, ct)
            ?? throw LoansErrors.ApplicationNotFound();
        application.Status = LoanApplicationStatus.REJECTED;
        application.RejectionReason = reason.Trim();
        await repository.SaveChangesAsync(ct);
        return LoanApplicationView.From(application);
    }

    public async Task<LoanView> SignAsync(Guid customerId, Guid offerId, string? code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw LoansErrors.ScaCodeInvalid();
        var application = await repository.GetApplicationAsync(offerId, ct)
            ?? throw LoansErrors.ApplicationNotFound();
        if (application.CustomerId != customerId || application.Status != LoanApplicationStatus.APPROVED
            || application.OfferedAmount is null || application.OfferedTermMonths is null)
            throw LoansErrors.InvalidState();
        var account = await cbs.GetAccountAsync(application.AccountId, ct);
        if (account is null || account.CustomerId != customerId
            || account.Status != AccountStatus.OPEN || account.Currency != "EUR")
            throw LoansErrors.AccountNotOpen();

        var validation = await cbs.ValidateScaTokenAsync(
            new ValidateScaTokenRequest(code, OtpPurpose.PAYMENT_APPROVAL, offerId), ct);
        if (!validation.Valid)
            throw LoansErrors.ScaCodeInvalid();

        var loan = new Loan
        {
            CustomerId = customerId,
            ApplicationId = application.Id,
            AccountId = application.AccountId,
            PrincipalAmount = application.OfferedAmount.Value,
            RemainingPrincipal = application.OfferedAmount.Value,
            InterestRate = application.InterestRate ?? 5m,
            TermMonths = application.OfferedTermMonths.Value,
            Status = LoanStatus.APPROVED,
            CreatedAt = clock.UtcNow
        };

        await cbs.CreditPostingAsync(
            new PostingRequest(application.AccountId, loan.PrincipalAmount, "EUR", TransactionType.LOAN, loan.Id),
            $"loan-payout:{loan.Id}",
            ct);

        loan.Status = LoanStatus.DISBURSED;
        application.Status = LoanApplicationStatus.DISBURSED;
        application.LoanId = loan.Id;
        application.LoanStatus = LoanStatus.DISBURSED;
        application.DisbursedAt = clock.UtcNow;

        var schedule = BuildSchedule(loan);
        repository.Add(loan);
        repository.AddRange(schedule);
        await repository.SaveChangesAsync(ct);
        return LoanView.From(loan);
    }

    public async Task<LoanApplicationView> DeclineAsync(Guid customerId, Guid offerId, CancellationToken ct = default)
    {
        var application = await repository.GetApplicationAsync(offerId, ct)
            ?? throw LoansErrors.ApplicationNotFound();
        if (application.CustomerId != customerId)
            throw LoansErrors.CustomerNotEligible();
        application.Status = LoanApplicationStatus.DECLINED;
        await repository.SaveChangesAsync(ct);
        return LoanApplicationView.From(application);
    }

    public async Task<IReadOnlyList<LoanView>> ListLoansAsync(Guid customerId, CancellationToken ct = default)
    {
        var loans = await repository.ListLoansForCustomerAsync(customerId, ct);
        return loans.Select(LoanView.From).ToArray();
    }

    public async Task<IReadOnlyList<LoanInstallmentView>> GetScheduleAsync(Guid customerId, Guid loanId, CancellationToken ct = default)
    {
        var loan = await repository.GetLoanAsync(loanId, ct);
        if (loan is null || loan.CustomerId != customerId)
            throw LoansErrors.ApplicationNotFound();
        var installments = await repository.GetScheduleAsync(loanId, ct);
        return installments.Select(LoanInstallmentView.From).ToArray();
    }

    public async Task<LoanCalculatorView> CalculateAsync(decimal amount, int termMonths, CancellationToken ct = default)
    {
        if (amount < 500m || amount > 100_000m || termMonths < 6 || termMonths > 120)
            throw LoansErrors.Validation("Loan amount or term is outside the supported range.");
        var rate = 0.05m / 12m;
        var monthly = amount * rate / (1m - (decimal)Math.Pow((double)(1m + rate), -termMonths));
        monthly = decimal.Round(monthly, 2);
        var total = decimal.Round(monthly * termMonths, 2);
        return new LoanCalculatorView(
            monthly.ToString("F2", CultureInfo.InvariantCulture),
            total.ToString("F2", CultureInfo.InvariantCulture));
    }

    public async Task<CreditCardAssessmentResponse> AssessCreditCardAsync(
        CreditCardAssessmentRequest request,
        CancellationToken ct = default)
    {
        if (!decimal.TryParse(request.RequestedLimit, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var requested)
            || requested < 100m || requested > 10_000m)
            return new CreditCardAssessmentResponse(CreditAssessmentDecision.REJECTED, "0.00");
        var customer = await crm.GetCustomerByIdAsync(request.CustomerId, ct);
        if (customer?.Status != CustomerStatus.ACTIVE)
            return new CreditCardAssessmentResponse(CreditAssessmentDecision.REJECTED, "0.00");
        return new CreditCardAssessmentResponse(
            CreditAssessmentDecision.APPROVED,
            requested.ToString("F2", CultureInfo.InvariantCulture));
    }

    public async Task<int> CollectInstallmentsAsync(CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(clock.UtcNow, GetEuropeVilniusTimeZone()).DateTime);
        var candidates = await repository.GetCollectionCandidatesAsync(today, ct);
        foreach (var installment in candidates)
        {
            var loan = await repository.GetLoanByInstallmentAsync(installment.Id, ct);
            if (loan is null) continue;

            if (!installment.Missed)
            {
                await eventBus.PublishAsync("Loans", new LoanInstallmentDueEvent(
                    loan.CustomerId,
                    loan.CustomerId,
                    loan.Id,
                    installment.TotalAmount.ToString("F2", CultureInfo.InvariantCulture),
                    installment.DueDate), ct);
            }

            try
            {
                await cbs.DebitPostingAsync(
                    new PostingRequest(
                        loan.AccountId,
                        installment.TotalAmount,
                        "EUR",
                        TransactionType.LOAN,
                        loan.Id),
                    $"loan-installment:{installment.Id}",
                    ct);
                installment.Paid = true;
                installment.PaidAt = clock.UtcNow;
                loan.RemainingPrincipal = Math.Max(0m, loan.RemainingPrincipal - installment.PrincipalAmount);
                if (loan.RemainingPrincipal == 0m)
                    loan.Status = LoanStatus.DISBURSED;
            }
            catch (Exception)
            {
                if (!installment.Missed)
                {
                    await eventBus.PublishAsync("Loans", new LoanInstallmentMissedEvent(
                        loan.CustomerId,
                        loan.CustomerId,
                        loan.Id,
                        installment.TotalAmount.ToString("F2", CultureInfo.InvariantCulture),
                        installment.DueDate), ct);
                }
                installment.Missed = true;
            }
        }
        await repository.SaveChangesAsync(ct);
        return candidates.Count;
    }

    public async Task<IReadOnlyList<CustomerLoanResponse>> GetCustomerLoansAsync(
        Guid customerId,
        CancellationToken ct = default)
    {
        var loans = await repository.ListLoansForCustomerAsync(customerId, ct);
        var response = new List<CustomerLoanResponse>();
        foreach (var loan in loans)
        {
            var schedule = await repository.GetScheduleAsync(loan.Id, ct);
            var next = schedule.FirstOrDefault(installment => !installment.Paid);
            response.Add(new CustomerLoanResponse(
                loan.Id,
                loan.PrincipalAmount.ToString("F2", CultureInfo.InvariantCulture),
                loan.Status,
                next?.DueDate));
        }
        return response;
    }

    private IReadOnlyList<LoanInstallment> BuildSchedule(Loan loan)
    {
        var installments = new List<LoanInstallment>();
        var principalPerMonth = decimal.Round(loan.PrincipalAmount / loan.TermMonths, 2);
        var remaining = loan.PrincipalAmount;
        var dueStart = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(clock.UtcNow, GetEuropeVilniusTimeZone()).DateTime);
        for (var number = 1; number <= loan.TermMonths; number++)
        {
            var principal = number == loan.TermMonths ? remaining : principalPerMonth;
            var interest = decimal.Round(remaining * (loan.InterestRate / 100m / 12m), 2);
            installments.Add(new LoanInstallment
            {
                LoanId = loan.Id,
                InstallmentNumber = number,
                DueDate = dueStart.AddMonths(number),
                PrincipalAmount = principal,
                InterestAmount = interest,
                TotalAmount = principal + interest
            });
            remaining -= principal;
        }
        return installments;
    }

    private static TimeZoneInfo GetEuropeVilniusTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Vilnius"); }
        catch { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw"); }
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
    int? CreditScore,
    string? OfferedAmount,
    decimal? InterestRate,
    int? OfferedTermMonths,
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
        application.CreditScore,
        application.OfferedAmount?.ToString("F2", CultureInfo.InvariantCulture),
        application.InterestRate,
        application.OfferedTermMonths,
        application.CreatedAt);
}

public sealed record LoanView(
    Guid Id,
    Guid CustomerId,
    Guid AccountId,
    string Amount,
    string RemainingPrincipal,
    decimal InterestRate,
    int TermMonths,
    LoanStatus Status,
    DateTimeOffset CreatedAt)
{
    public static LoanView From(Loan loan) => new(
        loan.Id,
        loan.CustomerId,
        loan.AccountId,
        loan.PrincipalAmount.ToString("F2", CultureInfo.InvariantCulture),
        loan.RemainingPrincipal.ToString("F2", CultureInfo.InvariantCulture),
        loan.InterestRate,
        loan.TermMonths,
        loan.Status,
        loan.CreatedAt);
}

public sealed record LoanInstallmentView(
    Guid Id,
    int InstallmentNumber,
    DateOnly DueDate,
    string PrincipalAmount,
    string InterestAmount,
    string TotalAmount,
    bool Paid)
{
    public static LoanInstallmentView From(LoanInstallment installment) => new(
        installment.Id,
        installment.InstallmentNumber,
        installment.DueDate,
        installment.PrincipalAmount.ToString("F2", CultureInfo.InvariantCulture),
        installment.InterestAmount.ToString("F2", CultureInfo.InvariantCulture),
        installment.TotalAmount.ToString("F2", CultureInfo.InvariantCulture),
        installment.Paid);
}

public sealed record LoanCalculatorView(string MonthlyPayment, string TotalCost);

using EBank.Loans.Contracts.Enums;

namespace EBank.Loans.Contracts.Internal;

/// <summary>
/// Spec §10.8.2: internal endpoints exposed by Loans in modular-monolith form.
/// </summary>
public interface ILoansInternalApi
{
    Task<CreditCardAssessmentResponse> AssessCreditCardAsync(
        CreditCardAssessmentRequest request,
        CancellationToken ct = default);

    Task<IReadOnlyList<CustomerLoanResponse>> GetCustomerLoansAsync(
        Guid customerId,
        CancellationToken ct = default);
}

public sealed record CreditCardAssessmentRequest(
    Guid CustomerId,
    string RequestedLimit);

public sealed record CreditCardAssessmentResponse(
    CreditAssessmentDecision Decision,
    string CreditLimit);

public sealed record CustomerLoanResponse(
    Guid Id,
    string Amount,
    LoanStatus Status,
    DateOnly? NextDueDate);

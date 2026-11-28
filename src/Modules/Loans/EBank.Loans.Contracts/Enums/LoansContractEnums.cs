using System.Text.Json.Serialization;

namespace EBank.Loans.Contracts.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LoanApplicationStatus
{
    PENDING_REVIEW,
    APPROVED,
    REJECTED,
    DECLINED,
    DISBURSED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LoanStatus
{
    PENDING_REVIEW,
    APPROVED,
    REJECTED,
    DISBURSED,
    DECLINED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CreditAssessmentDecision
{
    APPROVED,
    REJECTED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LoanPurpose
{
    HOME,
    CAR,
    EDUCATION,
    PERSONAL,
    BUSINESS,
    OTHER
}

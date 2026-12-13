using System.Text.Json.Serialization;

namespace EBank.Kyc.Contracts.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CaseType
{
    ONBOARDING,
    PERIODIC_REVIEW,
    CHANGE_REVIEW
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CaseStatus
{
    DRAFT,
    SUBMITTED,
    CHECKS_IN_PROGRESS,
    PENDING_CUSTOMER,
    MANUAL_REVIEW,
    AWAITING_SECOND_APPROVAL,
    APPROVED,
    REJECTED,
    EXPIRED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RiskLevel
{
    LOW,
    MEDIUM,
    HIGH
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SubjectType
{
    INDIVIDUAL,
    LEGAL_ENTITY
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PartyRole
{
    SUBJECT,
    REPRESENTATIVE,
    UBO
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DocType
{
    PASSPORT,
    ID_CARD,
    RESIDENCE_PERMIT,
    SELFIE,
    PROOF_OF_ADDRESS,
    REGISTRY_EXTRACT,
    UBO_DECLARATION
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DocStatus
{
    UPLOADED,
    VERIFIED,
    REJECTED,
    EXPIRED
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CheckType
{
    IDENTITY_DOC,
    LIVENESS,
    SANCTIONS,
    PEP,
    REGISTRY,
    UBO_MATCH
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CheckResult
{
    PASS,
    FAIL,
    HIT,
    ERROR
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Decision
{
    APPROVE,
    REJECT,
    REQUEST_INFO
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RejectReason
{
    SANCTIONS_MATCH,
    FRAUD_SUSPECTED,
    DOCUMENTS_INVALID,
    OTHER
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleFactor
{
    COUNTRY,
    SUBJECT_TYPE,
    STRUCTURE,
    PEP,
    CHECK_RESULT
}

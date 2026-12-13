using System.Text.Json.Serialization;
using EBank.Kyc.Contracts.Enums;

namespace EBank.Kyc.Domain;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KycActorType
{
    CUSTOMER,
    EMPLOYEE,
    SYSTEM
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InfoRequestStatus
{
    OPEN,
    FULFILLED,
    EXPIRED
}

public sealed class KycCase
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid UserId { get; set; }
    public SubjectType SubjectType { get; set; } = SubjectType.INDIVIDUAL;
    public CaseType CaseType { get; set; } = CaseType.ONBOARDING;
    public CaseStatus Status { get; set; } = CaseStatus.DRAFT;
    public DateOnly? DueDate { get; set; }
    public int RiskScore { get; set; }
    public RiskLevel RiskLevel { get; set; } = RiskLevel.LOW;
    public int IdvAttempts { get; set; }
    public Guid? AssignedOfficerId { get; set; }
    public DateOnly? NextReviewDate { get; set; }
    public long Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public string GetCustomerLabel() => Status switch
    {
        CaseStatus.DRAFT => "NOT SUBMITTED",
        CaseStatus.SUBMITTED or CaseStatus.CHECKS_IN_PROGRESS => "CHECKING",
        CaseStatus.PENDING_CUSTOMER => "INFORMATION REQUESTED",
        CaseStatus.MANUAL_REVIEW or CaseStatus.AWAITING_SECOND_APPROVAL => "IN REVIEW",
        CaseStatus.APPROVED => "VERIFIED",
        CaseStatus.REJECTED => "NOT APPROVED",
        CaseStatus.EXPIRED => "EXPIRED",
        _ => "IN REVIEW"
    };
}

public sealed class SubjectSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Guid SourceEventId { get; set; }
    public long Version { get; set; } = 1;
    public SubjectType SubjectType { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? PersonalCode { get; set; }
    public DateOnly? DateOfBirth { get; set; }
    public string? Nationality { get; set; }
    public string? ResidenceCountry { get; set; }
    public string? RegistrationNumber { get; set; }
    public string? RegistrationCountry { get; set; }
    public string? AddressText { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class SnapshotParty
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SnapshotId { get; set; }
    public PartyRole Role { get; set; }
    public Guid? PersonCustomerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? PersonalCode { get; set; }
    public string Country { get; set; } = string.Empty;
    public decimal? SharePercent { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
}

public sealed class Document
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public DocType Type { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string StorageRef { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public string ContentBase64 { get; set; } = string.Empty;
    public DocStatus Status { get; set; } = DocStatus.UPLOADED;
    public DateOnly? ExpiresOn { get; set; }
    public string? RejectionReason { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
}

public sealed class VerificationCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public Guid? PartyId { get; set; }
    public CheckType Type { get; set; }
    public CheckResult Result { get; set; }
    public string? ExternalRef { get; set; }
    public string? DetailsJson { get; set; }
    public Guid? ClearedById { get; set; }
    public string? ClearComment { get; set; }
    public DateTimeOffset? ClearedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public bool IsUnclearedHit => Result == CheckResult.HIT && ClearedById is null;
}

public sealed class ReviewDecision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public Guid OfficerId { get; set; }
    public Decision Decision { get; set; }
    public int? ApprovalOrder { get; set; }
    public string? Comment { get; set; }
    public RejectReason? RejectReason { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
}

public sealed class InformationRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public string DocumentTypesCsv { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset DueAt { get; set; }
    public InfoRequestStatus Status { get; set; } = InfoRequestStatus.OPEN;
    public DateTimeOffset? RemindedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class KycAuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public string Actor { get; set; } = string.Empty;
    public KycActorType ActorType { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

using EBank.Aml.Contracts.Enums;

namespace EBank.Aml.Domain;

// Entities defined in spec §11.7.1 (configuration), §11.7.2 (business), and §11.7.3 (replicas).
// Domain has zero dependencies on EF Core, ASP.NET, or other modules.

public sealed class AmlRule
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public RuleType Type { get; set; }
    public decimal? Threshold { get; set; }
    public int? PeriodHours { get; set; }
    public int? MinCount { get; set; }
    public int Weight { get; set; }
    public RuleAction Action { get; set; }
    public bool Active { get; set; }
}

public sealed class HighRiskCountry
{
    public string CountryCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset AddedAt { get; set; }
}

public sealed class AmlConfig
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class WatchlistEntry
{
    public Guid Id { get; set; }
    public WatchlistType ListType { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateOnly? BirthDate { get; set; }
    public string? IdentificationCode { get; set; }
    public string? CountryCode { get; set; }
    public string Source { get; set; } = string.Empty;
}

public sealed class AmlAlert
{
    public Guid Id { get; set; }
    public Guid ReferenceId { get; set; }
    public ScreeningSource Source { get; set; }
    public Guid CustomerId { get; set; }
    public Guid? CaseId { get; set; }
    public int RiskScore { get; set; }
    public List<string> RuleCodes { get; set; } = [];
    public AlertReason Reason { get; set; }
    public bool Held { get; set; }
    public AlertStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AmlCase
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Guid AssignedEmployeeId { get; set; }
    public CaseStatus Status { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public int Version { get; set; }
}

public sealed class FiuReport
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public string Reason { get; set; } = string.Empty;
    public List<Guid> RelatedTransactionIds { get; set; } = [];
    public string FiuReference { get; set; } = string.Empty;
    public Guid ReportedByEmployeeId { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
}

public sealed class AuditEntry
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Employee
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public EmployeeRole Role { get; set; }
}

public sealed class AmlTransaction
{
    public Guid Id { get; set; }
    public ScreeningSource Source { get; set; }
    public Guid CustomerId { get; set; }
    public Guid? AccountId { get; set; }
    public Guid? InitiatedByUserId { get; set; }
    public TransactionDirection Direction { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public decimal AmountEur { get; set; }
    public string? CounterpartyName { get; set; }
    public string? CounterpartyIban { get; set; }
    public string? CounterpartyCountry { get; set; }
    public AmlTransactionStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AmlCustomer
{
    public Guid CustomerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public AmlCustomerType Type { get; set; }
    public string IdentificationCode { get; set; } = string.Empty;
    public RiskLevel? KycRiskLevel { get; set; }
    public AmlKycStatus? KycStatus { get; set; }
    public DateOnly? CustomerSince { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

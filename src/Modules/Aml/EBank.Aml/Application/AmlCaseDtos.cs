namespace EBank.Aml.Application;

// DTOs for AML back-office endpoints (AML-06..AML-11; spec §11.8.2).
// Monetary amounts are formatted as two-decimal strings (spec §3.2, §11.8).
// Enum values are serialized as UPPER_SNAKE_CASE strings matching the spec contract.

public sealed record AlertQueueItemDto(
    Guid Id,
    int RiskScore,
    string Status,
    string Reason,
    string Source,
    Guid CustomerId,
    string CustomerName,
    IReadOnlyList<string> RuleCodes,
    string Amount,
    string Currency,
    bool Held,
    DateTimeOffset CreatedAt,
    Guid? CaseId
);

public sealed record AlertQueuePageDto(
    IReadOnlyList<AlertQueueItemDto> Items,
    int Page,
    int Size,
    int TotalItems
);

public sealed record TakeAlertRequest(Guid AlertId);

public sealed record AmlCaseDto(
    Guid Id,
    Guid CustomerId,
    Guid AssignedEmployeeId,
    string Status,
    string? Comment,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt
);

public sealed record MatchedRuleDto(
    string Code,
    string Name,
    int Weight
);

public sealed record CaseAlertDetailDto(
    Guid Id,
    int RiskScore,
    string Reason,
    bool Held,
    IReadOnlyList<MatchedRuleDto> Rules
);

public sealed record CaseTransactionDetailDto(
    Guid Id,
    string Source,
    string Amount,
    string Currency,
    string AmountEur,
    string? CounterpartyName,
    string? CounterpartyIban,
    string? CounterpartyCountry,
    string Status,
    DateTimeOffset CreatedAt
);

public sealed record CaseCustomerDetailDto(
    Guid Id,
    string Name,
    string Type,
    string? KycRiskLevel,
    DateOnly? CustomerSince
);

public sealed record EarlierCaseDto(
    Guid Id,
    string Status,
    DateTimeOffset? ClosedAt
);

public sealed record DailyOutgoingHistoryDto(
    DateOnly Date,
    string TotalOutgoingAmountEur
);

public sealed record CustomerTransactionSummaryDto(
    Guid Id,
    DateTimeOffset CreatedAt,
    string Direction,
    string Amount,
    string Currency,
    string? CounterpartyName,
    string Status
);

public sealed record CaseAuditEntryDto(
    DateTimeOffset Time,
    Guid EmployeeId,
    string EmployeeName,
    string Action,
    string? OldValue,
    string? NewValue
);

public sealed record AmlCaseDetailsDto(
    Guid Id,
    Guid CustomerId,
    Guid AssignedEmployeeId,
    string Status,
    string? Comment,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    IReadOnlyList<CaseAlertDetailDto> Alerts,
    CaseTransactionDetailDto? Transaction,
    CaseCustomerDetailDto Customer,
    IReadOnlyList<EarlierCaseDto> EarlierCases,
    IReadOnlyList<DailyOutgoingHistoryDto> History,
    IReadOnlyList<CustomerTransactionSummaryDto> Transactions,
    IReadOnlyList<CaseAuditEntryDto> Audit
);

public sealed record CloseCaseRequest(
    string? Status,
    string? Comment
);

public sealed record ReportToFiuRequest(
    string? Comment,
    string? Reason,
    IReadOnlyList<Guid>? RelatedTransactionIds
);

public sealed record FiuReportResponseDto(
    string FiuReportRef,
    DateTimeOffset ReportedAt
);

using EBank.Aml.Domain;

namespace EBank.Aml.Application;

public sealed record AlertQueueFilter(
    AlertStatus Status,
    string? RuleCode,
    int? MinScore,
    int? MaxScore,
    DateTimeOffset? From,
    DateTimeOffset? To,
    string? Query,
    string SortField,
    bool Descending,
    int Page,
    int Size
);

public interface IAmlRepository
{
    Task<AmlTransaction?> GetTransactionAsync(Guid referenceId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, AmlTransaction>> GetTransactionsByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default);
    Task<IReadOnlyList<AmlTransaction>> ListCompletedOutgoingSinceAsync(Guid customerId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task<IReadOnlyList<AmlTransaction>> ListCustomerTransactionsSinceAsync(Guid customerId, DateTimeOffset from, CancellationToken ct = default);
    void Add(AmlTransaction transaction);

    Task<AmlAlert?> GetAlertByIdAsync(Guid alertId, CancellationToken ct = default);
    Task<AmlAlert?> GetAlertByReferenceIdAsync(Guid referenceId, CancellationToken ct = default);
    Task<(IReadOnlyList<AmlAlert> Items, int TotalItems)> ListAlertsAsync(
        AlertQueueFilter filter,
        CancellationToken ct = default);
    Task<IReadOnlyList<AmlAlert>> ListNewAlertsByCustomerAsync(Guid customerId, CancellationToken ct = default);
    Task<IReadOnlyList<AmlAlert>> ListAlertsByCaseIdAsync(Guid caseId, CancellationToken ct = default);
    Task<bool> HasNewHeldAlertAsync(Guid customerId, CancellationToken ct = default);
    void Add(AmlAlert alert);

    Task<AmlCase?> GetCaseByIdAsync(Guid caseId, CancellationToken ct = default);
    Task<AmlCase?> GetOpenCaseByCustomerAsync(Guid customerId, CancellationToken ct = default);
    Task<IReadOnlyList<AmlCase>> ListCasesByCustomerAsync(Guid customerId, CancellationToken ct = default);
    void Add(AmlCase amlCase);

    Task<FiuReport?> GetFiuReportByCaseIdAsync(Guid caseId, CancellationToken ct = default);
    void Add(FiuReport report);

    Task<AmlCustomer?> GetCustomerAsync(Guid customerId, CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, AmlCustomer>> GetCustomersByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct = default);
    void Add(AmlCustomer customer);

    Task<IReadOnlyList<AmlRule>> ListActiveRulesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AmlRule>> ListAllRulesAsync(CancellationToken ct = default);
    Task<IReadOnlySet<string>> GetHighRiskCountryCodesAsync(CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, string>> GetConfigAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WatchlistEntry>> ListWatchlistEntriesAsync(CancellationToken ct = default);

    void Add(AuditEntry entry);
    Task<IReadOnlyList<AuditEntry>> ListAuditEntriesAsync(string entityType, Guid entityId, CancellationToken ct = default);

    Task<bool> TryMarkEventProcessedAsync(Guid eventId, string consumer, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

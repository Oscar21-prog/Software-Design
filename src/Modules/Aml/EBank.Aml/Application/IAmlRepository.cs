using EBank.Aml.Domain;

namespace EBank.Aml.Application;

public interface IAmlRepository
{
    Task<AmlTransaction?> GetTransactionAsync(Guid referenceId, CancellationToken ct = default);
    Task<IReadOnlyList<AmlTransaction>> ListCompletedOutgoingSinceAsync(Guid customerId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    void Add(AmlTransaction transaction);

    Task<AmlAlert?> GetAlertByReferenceIdAsync(Guid referenceId, CancellationToken ct = default);
    Task<bool> HasNewHeldAlertAsync(Guid customerId, CancellationToken ct = default);
    void Add(AmlAlert alert);

    Task<AmlCase?> GetOpenCaseByCustomerAsync(Guid customerId, CancellationToken ct = default);

    Task<AmlCustomer?> GetCustomerAsync(Guid customerId, CancellationToken ct = default);
    void Add(AmlCustomer customer);

    Task<IReadOnlyList<AmlRule>> ListActiveRulesAsync(CancellationToken ct = default);
    Task<IReadOnlySet<string>> GetHighRiskCountryCodesAsync(CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, string>> GetConfigAsync(CancellationToken ct = default);

    void Add(AuditEntry entry);
    Task<IReadOnlyList<AuditEntry>> ListAuditEntriesAsync(string entityType, Guid entityId, CancellationToken ct = default);

    Task<bool> TryMarkEventProcessedAsync(Guid eventId, string consumer, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

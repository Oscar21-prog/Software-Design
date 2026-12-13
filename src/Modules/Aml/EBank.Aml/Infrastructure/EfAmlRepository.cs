using EBank.Aml.Application;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using Microsoft.EntityFrameworkCore;

namespace EBank.Aml.Infrastructure;

public sealed class EfAmlRepository(AmlDbContext db, IClock clock) : IAmlRepository
{
    public Task<AmlTransaction?> GetTransactionAsync(Guid referenceId, CancellationToken ct = default) =>
        db.Transactions.FirstOrDefaultAsync(t => t.Id == referenceId, ct);

    public async Task<IReadOnlyDictionary<Guid, AmlTransaction>> GetTransactionsByIdsAsync(
        IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        var idSet = ids.Distinct().ToList();
        if (idSet.Count == 0)
            return new Dictionary<Guid, AmlTransaction>();

        return await db.Transactions
            .Where(t => idSet.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, ct);
    }

    public async Task<IReadOnlyList<AmlTransaction>> ListCompletedOutgoingSinceAsync(
        Guid customerId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
        await db.Transactions
            .Where(t => t.CustomerId == customerId
                        && t.Direction == TransactionDirection.OUTGOING
                        && t.Status == AmlTransactionStatus.COMPLETED
                        && t.CreatedAt >= from
                        && t.CreatedAt <= to)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AmlTransaction>> ListCustomerTransactionsSinceAsync(
        Guid customerId, DateTimeOffset from, CancellationToken ct = default) =>
        await db.Transactions
            .Where(t => t.CustomerId == customerId && t.CreatedAt >= from)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(ct);

    public void Add(AmlTransaction transaction) => db.Transactions.Add(transaction);

    public Task<AmlAlert?> GetAlertByIdAsync(Guid alertId, CancellationToken ct = default) =>
        db.Alerts.FirstOrDefaultAsync(a => a.Id == alertId, ct);

    public Task<AmlAlert?> GetAlertByReferenceIdAsync(Guid referenceId, CancellationToken ct = default) =>
        db.Alerts.FirstOrDefaultAsync(a => a.ReferenceId == referenceId, ct);

    public async Task<(IReadOnlyList<AmlAlert> Items, int TotalItems)> ListAlertsAsync(
        AlertQueueFilter filter,
        CancellationToken ct = default)
    {
        var query = db.Alerts.Where(a => a.Status == filter.Status);

        if (filter.MinScore.HasValue)
            query = query.Where(a => a.RiskScore >= filter.MinScore.Value);
        if (filter.MaxScore.HasValue)
            query = query.Where(a => a.RiskScore <= filter.MaxScore.Value);
        if (filter.From.HasValue)
            query = query.Where(a => a.CreatedAt >= filter.From.Value);
        if (filter.To.HasValue)
            query = query.Where(a => a.CreatedAt <= filter.To.Value);

        var hasRuleFilter = !string.IsNullOrWhiteSpace(filter.RuleCode);
        var hasSearchFilter = !string.IsNullOrWhiteSpace(filter.Query);

        if (!hasRuleFilter && !hasSearchFilter)
        {
            var total = await query.CountAsync(ct);

            IOrderedQueryable<AmlAlert> ordered = (filter.SortField, filter.Descending) switch
            {
                ("createdAt", true) => query.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.RiskScore),
                ("createdAt", false) => query.OrderBy(a => a.CreatedAt).ThenByDescending(a => a.RiskScore),
                ("riskScore", false) => query.OrderBy(a => a.RiskScore).ThenByDescending(a => a.CreatedAt),
                _ => query.OrderByDescending(a => a.RiskScore).ThenByDescending(a => a.CreatedAt)
            };

            var paged = await ordered
                .Skip(filter.Page * filter.Size)
                .Take(filter.Size)
                .ToListAsync(ct);

            return (paged, total);
        }

        // AML-13: ruleCode (JSON column) and q (alert ID, customer name, or counterparty IBAN)
        // are evaluated cleanly across both PostgreSQL and EF InMemory.
        var candidates = await query.ToListAsync(ct);

        if (hasRuleFilter)
        {
            var targetRule = filter.RuleCode!.Trim();
            candidates = candidates
                .Where(a => a.RuleCodes.Any(code => string.Equals(code, targetRule, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        if (hasSearchFilter && candidates.Count > 0)
        {
            var term = filter.Query!.Trim();
            var txById = await GetTransactionsByIdsAsync(candidates.Select(a => a.ReferenceId), ct);
            var customerById = await GetCustomersByIdsAsync(candidates.Select(a => a.CustomerId), ct);

            candidates = candidates.Where(a =>
            {
                if (a.Id.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (customerById.TryGetValue(a.CustomerId, out var customer)
                    && !string.IsNullOrWhiteSpace(customer.Name)
                    && customer.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (txById.TryGetValue(a.ReferenceId, out var tx)
                    && !string.IsNullOrWhiteSpace(tx.CounterpartyIban)
                    && tx.CounterpartyIban.Contains(term, StringComparison.OrdinalIgnoreCase))
                    return true;

                return false;
            }).ToList();
        }

        var orderedList = (filter.SortField, filter.Descending) switch
        {
            ("createdAt", true) => candidates.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.RiskScore),
            ("createdAt", false) => candidates.OrderBy(a => a.CreatedAt).ThenByDescending(a => a.RiskScore),
            ("riskScore", false) => candidates.OrderBy(a => a.RiskScore).ThenByDescending(a => a.CreatedAt),
            _ => candidates.OrderByDescending(a => a.RiskScore).ThenByDescending(a => a.CreatedAt)
        };

        var totalFiltered = candidates.Count;
        var items = orderedList
            .Skip(filter.Page * filter.Size)
            .Take(filter.Size)
            .ToList();

        return (items, totalFiltered);
    }

    public async Task<IReadOnlyList<AmlAlert>> ListNewAlertsByCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        await db.Alerts
            .Where(a => a.CustomerId == customerId && a.Status == AlertStatus.NEW)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AmlAlert>> ListAlertsByCaseIdAsync(Guid caseId, CancellationToken ct = default) =>
        await db.Alerts
            .Where(a => a.CaseId == caseId)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);

    public Task<bool> HasNewHeldAlertAsync(Guid customerId, CancellationToken ct = default) =>
        db.Alerts.AnyAsync(a => a.CustomerId == customerId && a.Status == AlertStatus.NEW && a.Held, ct);

    public void Add(AmlAlert alert) => db.Alerts.Add(alert);

    public Task<AmlCase?> GetCaseByIdAsync(Guid caseId, CancellationToken ct = default) =>
        db.Cases.FirstOrDefaultAsync(c => c.Id == caseId, ct);

    public Task<AmlCase?> GetOpenCaseByCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        db.Cases.FirstOrDefaultAsync(c => c.CustomerId == customerId && c.Status == CaseStatus.IN_REVIEW, ct);

    public async Task<IReadOnlyList<AmlCase>> ListCasesByCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        await db.Cases
            .Where(c => c.CustomerId == customerId)
            .OrderByDescending(c => c.OpenedAt)
            .ToListAsync(ct);

    public void Add(AmlCase amlCase) => db.Cases.Add(amlCase);

    public Task<FiuReport?> GetFiuReportByCaseIdAsync(Guid caseId, CancellationToken ct = default) =>
        db.FiuReports.FirstOrDefaultAsync(r => r.CaseId == caseId, ct);

    public void Add(FiuReport report) => db.FiuReports.Add(report);

    public Task<AmlCustomer?> GetCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        db.Customers.FirstOrDefaultAsync(c => c.CustomerId == customerId, ct);

    public async Task<IReadOnlyDictionary<Guid, AmlCustomer>> GetCustomersByIdsAsync(
        IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        var idSet = ids.Distinct().ToList();
        if (idSet.Count == 0)
            return new Dictionary<Guid, AmlCustomer>();

        return await db.Customers
            .Where(c => idSet.Contains(c.CustomerId))
            .ToDictionaryAsync(c => c.CustomerId, ct);
    }

    public void Add(AmlCustomer customer) => db.Customers.Add(customer);

    public async Task<IReadOnlyList<AmlRule>> ListActiveRulesAsync(CancellationToken ct = default) =>
        await db.Rules.Where(r => r.Active).OrderBy(r => r.Code).ToListAsync(ct);

    public async Task<IReadOnlyList<AmlRule>> ListAllRulesAsync(CancellationToken ct = default) =>
        await db.Rules.OrderBy(r => r.Code).ToListAsync(ct);

    public async Task<IReadOnlySet<string>> GetHighRiskCountryCodesAsync(CancellationToken ct = default)
    {
        var codes = await db.HighRiskCountries.Select(c => c.CountryCode).ToListAsync(ct);
        return codes.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetConfigAsync(CancellationToken ct = default) =>
        await db.Configs.ToDictionaryAsync(c => c.Key, c => c.Value, StringComparer.Ordinal, ct);

    public async Task<IReadOnlyList<WatchlistEntry>> ListWatchlistEntriesAsync(CancellationToken ct = default) =>
        await db.WatchlistEntries.ToListAsync(ct);

    public void Add(AuditEntry entry) => db.AuditEntries.Add(entry);

    public async Task<IReadOnlyList<AuditEntry>> ListAuditEntriesAsync(string entityType, Guid entityId, CancellationToken ct = default) =>
        await db.AuditEntries
            .Where(e => e.EntityType == entityType && e.EntityId == entityId)
            .OrderBy(e => e.CreatedAt)
            .ToListAsync(ct);

    public async Task<bool> TryMarkEventProcessedAsync(Guid eventId, string consumer, CancellationToken ct = default)
    {
        if (await db.Inbox.AnyAsync(m => m.EventId == eventId && m.ConsumerModule == consumer, ct))
            return false;
        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = consumer, ProcessedAt = clock.UtcNow });
        return true;
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw AmlErrors.VersionConflict();
        }
    }
}

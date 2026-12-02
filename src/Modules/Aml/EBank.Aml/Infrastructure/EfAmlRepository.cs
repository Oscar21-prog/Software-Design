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

    public async Task<IReadOnlyList<AmlTransaction>> ListCompletedOutgoingSinceAsync(
        Guid customerId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
        await db.Transactions
            .Where(t => t.CustomerId == customerId
                        && t.Direction == TransactionDirection.OUTGOING
                        && t.Status == AmlTransactionStatus.COMPLETED
                        && t.CreatedAt >= from
                        && t.CreatedAt <= to)
            .ToListAsync(ct);

    public void Add(AmlTransaction transaction) => db.Transactions.Add(transaction);

    public Task<AmlAlert?> GetAlertByReferenceIdAsync(Guid referenceId, CancellationToken ct = default) =>
        db.Alerts.FirstOrDefaultAsync(a => a.ReferenceId == referenceId, ct);

    public Task<bool> HasNewHeldAlertAsync(Guid customerId, CancellationToken ct = default) =>
        db.Alerts.AnyAsync(a => a.CustomerId == customerId && a.Status == AlertStatus.NEW && a.Held, ct);

    public void Add(AmlAlert alert) => db.Alerts.Add(alert);

    public Task<AmlCase?> GetOpenCaseByCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        db.Cases.FirstOrDefaultAsync(c => c.CustomerId == customerId && c.Status == CaseStatus.IN_REVIEW, ct);

    public Task<AmlCustomer?> GetCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        db.Customers.FirstOrDefaultAsync(c => c.CustomerId == customerId, ct);

    public void Add(AmlCustomer customer) => db.Customers.Add(customer);

    public async Task<IReadOnlyList<AmlRule>> ListActiveRulesAsync(CancellationToken ct = default) =>
        await db.Rules.Where(r => r.Active).OrderBy(r => r.Code).ToListAsync(ct);

    public async Task<IReadOnlySet<string>> GetHighRiskCountryCodesAsync(CancellationToken ct = default)
    {
        var codes = await db.HighRiskCountries.Select(c => c.CountryCode).ToListAsync(ct);
        return codes.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetConfigAsync(CancellationToken ct = default) =>
        await db.Configs.ToDictionaryAsync(c => c.Key, c => c.Value, StringComparer.Ordinal, ct);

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

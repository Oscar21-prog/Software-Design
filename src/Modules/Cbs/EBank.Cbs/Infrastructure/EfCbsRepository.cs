using EBank.BuildingBlocks.Audit;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Cbs.Infrastructure;

public sealed class EfCbsRepository(CbsDbContext db, IClock clock) : ICbsRepository
{
    // Types counted by the daily limit (BR-03): payments and card purchases. Loan installments and
    // credit-card repayments are not outgoing payments (decision logged in docs/decisions.md).
    private static readonly TransactionType[] DailyLimitTypes =
        [TransactionType.INTERNAL, TransactionType.SEPA, TransactionType.SWIFT, TransactionType.CARD];

    public Task<Account?> GetAccountAsync(Guid accountId, CancellationToken ct = default) =>
        db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId, ct);

    public Task<Account?> GetAccountByIbanAsync(string iban, CancellationToken ct = default) =>
        db.Accounts.FirstOrDefaultAsync(a => a.Iban == iban, ct);

    public async Task<IReadOnlyList<Account>> ListAccountsByCustomerAsync(Guid customerId, CancellationToken ct = default) =>
        await db.Accounts.Where(a => a.CustomerId == customerId).OrderBy(a => a.OpenedAt).ToListAsync(ct);

    public Task<bool> IbanExistsAsync(string iban, CancellationToken ct = default) =>
        db.Accounts.AnyAsync(a => a.Iban == iban, ct);

    public Task<AccountSettings?> GetSettingsAsync(Guid accountId, CancellationToken ct = default) =>
        db.AccountSettings.FirstOrDefaultAsync(s => s.AccountId == accountId, ct);

    public void Add(Account account, AccountSettings settings)
    {
        db.Accounts.Add(account);
        db.AccountSettings.Add(settings);
    }

    public Task<AccountHold?> GetHoldAsync(Guid holdId, CancellationToken ct = default) =>
        db.Holds.FirstOrDefaultAsync(h => h.Id == holdId, ct);

    public Task<AccountHold?> GetHoldByTransactionIdAsync(Guid transactionId, CancellationToken ct = default) =>
        db.Holds.FirstOrDefaultAsync(h => h.TransactionId == transactionId, ct);

    public async Task<decimal> SumActiveHoldsAsync(Guid accountId, CancellationToken ct = default) =>
        await db.Holds.Where(h => h.AccountId == accountId && h.Status == HoldStatus.ACTIVE)
            .SumAsync(h => (decimal?)h.Amount, ct) ?? 0m;

    public void Add(AccountHold hold) => db.Holds.Add(hold);

    public Task<Transaction?> GetTransactionAsync(Guid transactionId, CancellationToken ct = default) =>
        db.Transactions.FirstOrDefaultAsync(t => t.Id == transactionId, ct);

    public Task<Transaction?> GetTransactionByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default) =>
        db.Transactions.FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, ct);

    public async Task<decimal> SumCompletedDebitsAsync(Guid accountId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var sum = await db.Transactions
            .Where(t => t.AccountId == accountId && t.Status == TransactionStatus.COMPLETED && t.Amount < 0
                        && DailyLimitTypes.Contains(t.Type)
                        && t.CompletedAt >= from && t.CompletedAt < to)
            .SumAsync(t => (decimal?)t.Amount, ct) ?? 0m;
        return -sum;
    }

    public async Task<IReadOnlyList<(Transaction Transaction, Payment? Payment)>> ListByCompletedAtAsync(
        DateTimeOffset from, DateTimeOffset to, TransactionStatus? status, CancellationToken ct = default)
    {
        var query = db.Transactions.Where(t => t.CompletedAt >= from && t.CompletedAt < to);
        if (status is not null) query = query.Where(t => t.Status == status);

        var rows = await (from t in query
                          join p in db.Payments on t.PaymentId equals p.Id into payments
                          from p in payments.DefaultIfEmpty()
                          orderby t.CompletedAt
                          select new { t, p }).ToListAsync(ct);
        return rows.Select(r => (r.t, (Payment?)r.p)).ToList();
    }

    public void Add(Transaction transaction) => db.Transactions.Add(transaction);

    public Task<Payment?> GetPaymentAsync(Guid paymentId, CancellationToken ct = default) =>
        db.Payments.FirstOrDefaultAsync(p => p.Id == paymentId, ct);

    public Task<Payment?> GetPaymentByIdempotencyKeyAsync(Guid createdById, string idempotencyKey, CancellationToken ct = default) =>
        db.Payments.FirstOrDefaultAsync(p => p.CreatedById == createdById && p.IdempotencyKey == idempotencyKey, ct);

    public void Add(Payment payment) => db.Payments.Add(payment);

    public Task<CustomerReplica?> GetCustomerReplicaAsync(Guid customerId, CancellationToken ct = default) =>
        db.CustomerReplicas.FirstOrDefaultAsync(c => c.CustomerId == customerId, ct);

    public void Add(CustomerReplica replica) => db.CustomerReplicas.Add(replica);

    public Task<OtpChallenge?> GetChallengeAsync(Guid challengeId, CancellationToken ct = default) =>
        db.OtpChallenges.FirstOrDefaultAsync(c => c.Id == challengeId, ct);

    public Task<OtpChallenge?> GetChallengeByScaTokenHashAsync(string scaTokenHash, CancellationToken ct = default) =>
        db.OtpChallenges.FirstOrDefaultAsync(c => c.ScaTokenHash == scaTokenHash, ct);

    public Task<int> CountChallengesSinceAsync(Guid userId, OtpPurpose purpose, DateTimeOffset since, CancellationToken ct = default) =>
        db.OtpChallenges.CountAsync(c => c.UserId == userId && c.Purpose == purpose && c.CreatedAt > since, ct);

    public void Add(OtpChallenge challenge) => db.OtpChallenges.Add(challenge);

    public Task<Session?> GetSessionAsync(Guid sessionId, CancellationToken ct = default) =>
        db.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct);

    public Task<Session?> GetSessionByRefreshTokenHashAsync(string refreshTokenHash, CancellationToken ct = default) =>
        db.Sessions.FirstOrDefaultAsync(s => s.RefreshTokenHash == refreshTokenHash, ct);

    public void Add(Session session) => db.Sessions.Add(session);

    public Task<UserDevice?> GetDeviceAsync(Guid userId, string deviceName, CancellationToken ct = default) =>
        db.UserDevices.FirstOrDefaultAsync(d => d.UserId == userId && d.DeviceName == deviceName, ct);

    public void Add(UserDevice device) => db.UserDevices.Add(device);

    public async Task<(IReadOnlyList<HistoryRow> Rows, int Total)> GetHistoryAsync(
        Guid accountId, HistoryFilter filter, int skip, int take, CancellationToken ct = default)
    {
        var own = db.Transactions.Where(t => t.AccountId == accountId);
        // BR-11: internal transfers received by this account are read from the payer's transaction.
        var received = db.Transactions.Where(t => t.ToAccountId == accountId && t.Type == TransactionType.INTERNAL
                                                  && t.Status == TransactionStatus.COMPLETED);
        if (filter.From is not null)
        {
            own = own.Where(t => t.CreatedAt >= filter.From);
            received = received.Where(t => t.CreatedAt >= filter.From);
        }
        if (filter.To is not null)
        {
            own = own.Where(t => t.CreatedAt < filter.To);
            received = received.Where(t => t.CreatedAt < filter.To);
        }
        if (filter.Type is not null)
        {
            own = own.Where(t => t.Type == filter.Type);
            received = received.Where(t => t.Type == filter.Type);
        }

        var ownRows = await (from t in own
                             join p in db.Payments on t.PaymentId equals p.Id into payments
                             from p in payments.DefaultIfEmpty()
                             select new { t, p }).ToListAsync(ct);
        var receivedRows = await (from t in received
                                  join p in db.Payments on t.PaymentId equals p.Id into payments
                                  from p in payments.DefaultIfEmpty()
                                  join a in db.Accounts on t.AccountId equals a.Id
                                  select new { t, p, a.Iban }).ToListAsync(ct);

        var rows = ownRows
            .Select(r => new HistoryRow(r.t.Id, r.t.CreatedAt, r.t.CompletedAt, r.t.Type, r.t.Status, r.t.Amount,
                r.t.Currency, r.t.CounterpartyName, r.t.CounterpartyIban, r.t.CounterpartyCountry, r.p?.Fee,
                r.p?.FxRate, r.p?.Purpose, r.t.PaymentId, r.t.ReferenceId))
            .Concat(receivedRows.Select(r => new HistoryRow(r.t.Id, r.t.CreatedAt, r.t.CompletedAt, r.t.Type,
                r.t.Status, r.p?.Amount ?? -r.t.Amount, r.p?.Currency ?? r.t.Currency, null, r.Iban,
                Iban.CountryOf(r.Iban), null, null, r.p?.Purpose, r.t.PaymentId, r.t.ReferenceId)))
            .Where(r => filter.MinAmount is null || Math.Abs(r.Amount) >= filter.MinAmount)
            .Where(r => filter.MaxAmount is null || Math.Abs(r.Amount) <= filter.MaxAmount)
            .Where(r => string.IsNullOrWhiteSpace(filter.Query) || Matches(r, filter.Query!))
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.TransactionId)
            .ToList();
        return (rows.Skip(skip).Take(take).ToList(), rows.Count);
    }

    private static bool Matches(HistoryRow row, string query)
    {
        var q = query.Trim();
        return (row.CounterpartyName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
               || (row.CounterpartyIban?.Contains(q.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ?? false)
               || (row.Purpose?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    public async Task<(IReadOnlyList<Payment> Items, int Total)> ListPaymentsAsync(
        IReadOnlyCollection<Guid> accountIds, PaymentStatus? status, int skip, int take, CancellationToken ct = default)
    {
        var query = db.Payments.Where(p => accountIds.Contains(p.SourceAccountId));
        if (status is not null) query = query.Where(p => p.Status == status);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(p => p.CreatedAt).Skip(skip).Take(take).ToListAsync(ct);
        return (items, total);
    }

    public async Task<IReadOnlyList<Payment>> ListExpiredPendingApprovalsAsync(DateTimeOffset now, CancellationToken ct = default) =>
        await db.Payments.Where(p => p.Status == PaymentStatus.PENDING_APPROVAL && p.ExpiresAt <= now).ToListAsync(ct);

    public async Task<IReadOnlyList<Payment>> ListDueAmlRetriesAsync(DateTimeOffset now, CancellationToken ct = default) =>
        await db.Payments.Where(p => p.NextAmlRetryAt != null && p.NextAmlRetryAt <= now).ToListAsync(ct);

    public async Task<IReadOnlyList<AccountHold>> ListExpiredCardHoldsAsync(DateTimeOffset now, CancellationToken ct = default) =>
        await db.Holds.Where(h => h.Status == HoldStatus.ACTIVE && h.ReferenceType == HoldReferenceType.CARD_AUTHORIZATION
                                  && h.ExpiresAt != null && h.ExpiresAt <= now).ToListAsync(ct);

    public Task<int> CountActiveHoldsAsync(Guid accountId, CancellationToken ct = default) =>
        db.Holds.CountAsync(h => h.AccountId == accountId && h.Status == HoldStatus.ACTIVE, ct);

    public Task<CustomerReplica?> GetIndividualReplicaByUserIdAsync(Guid userId, CancellationToken ct = default) =>
        db.CustomerReplicas.FirstOrDefaultAsync(c => c.UserId == userId && !c.IsLegalEntity, ct);

    public async Task<IReadOnlyList<AccountMandate>> ListActiveMandatesAsync(Guid accountId, CancellationToken ct = default) =>
        await db.Mandates.Where(m => m.AccountId == accountId && m.RemovedAt == null).OrderBy(m => m.CreatedAt).ToListAsync(ct);

    public Task<AccountMandate?> GetActiveMandateAsync(Guid accountId, Guid userId, CancellationToken ct = default) =>
        db.Mandates.FirstOrDefaultAsync(m => m.AccountId == accountId && m.UserId == userId && m.RemovedAt == null, ct);

    public async Task<IReadOnlyList<AccountMandate>> ListActiveMandatesByUserAsync(Guid userId, CancellationToken ct = default) =>
        await db.Mandates.Where(m => m.UserId == userId && m.RemovedAt == null).ToListAsync(ct);

    public void Add(AccountMandate mandate) => db.Mandates.Add(mandate);

    public async Task<IReadOnlyList<Beneficiary>> ListBeneficiariesAsync(Guid customerId, string? search, CancellationToken ct = default)
    {
        var list = await db.Beneficiaries.Where(b => b.CustomerId == customerId).OrderBy(b => b.Name).ToListAsync(ct);
        if (string.IsNullOrWhiteSpace(search)) return list;
        var q = search.Trim();
        return list.Where(b => b.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                               || b.Iban.Contains(q.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public Task<Beneficiary?> GetBeneficiaryAsync(Guid id, CancellationToken ct = default) =>
        db.Beneficiaries.FirstOrDefaultAsync(b => b.Id == id, ct);

    public Task<Beneficiary?> GetBeneficiaryByIbanAsync(Guid customerId, string iban, CancellationToken ct = default) =>
        db.Beneficiaries.FirstOrDefaultAsync(b => b.CustomerId == customerId && b.Iban == iban, ct);

    public void Add(Beneficiary beneficiary) => db.Beneficiaries.Add(beneficiary);
    public void Remove(Beneficiary beneficiary) => db.Beneficiaries.Remove(beneficiary);

    public async Task<IReadOnlyList<FxRate>> ListLatestFxRatesAsync(DateTimeOffset at, CancellationToken ct = default)
    {
        var rates = await db.FxRates.Where(r => r.ValidFrom <= at).ToListAsync(ct);
        return rates.GroupBy(r => (r.BaseCurrency, r.QuoteCurrency))
            .Select(g => g.OrderByDescending(r => r.ValidFrom).First()).ToList();
    }

    public Task<bool> FxRatesExistFromAsync(DateTimeOffset validFrom, CancellationToken ct = default) =>
        db.FxRates.AnyAsync(r => r.ValidFrom == validFrom, ct);

    public void Add(FxRate rate) => db.FxRates.Add(rate);

    public Task<EmployeeReplica?> GetEmployeeAsync(Guid userId, CancellationToken ct = default) =>
        db.Employees.FirstOrDefaultAsync(e => e.UserId == userId, ct);

    public void Add(AuditLogEntry entry) => db.AuditLog.Add(entry);

    public async Task<IReadOnlyList<AuditLogEntry>> ListAuditAsync(Guid entityId, int take, CancellationToken ct = default) =>
        await db.AuditLog.Where(e => e.Action.EndsWith(" " + entityId)).OrderByDescending(e => e.OccurredAt)
            .Take(take).ToListAsync(ct);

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
            throw CbsErrors.VersionConflict();
        }
    }
}

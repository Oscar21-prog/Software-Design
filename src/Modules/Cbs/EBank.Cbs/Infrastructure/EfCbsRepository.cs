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

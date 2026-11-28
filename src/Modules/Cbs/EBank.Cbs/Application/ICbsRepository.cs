using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>Persistence port of the CBS module. Implemented in Infrastructure with EF Core.</summary>
public interface ICbsRepository
{
    // Accounts
    Task<Account?> GetAccountAsync(Guid accountId, CancellationToken ct = default);
    Task<Account?> GetAccountByIbanAsync(string iban, CancellationToken ct = default);
    Task<IReadOnlyList<Account>> ListAccountsByCustomerAsync(Guid customerId, CancellationToken ct = default);
    Task<bool> IbanExistsAsync(string iban, CancellationToken ct = default);
    Task<AccountSettings?> GetSettingsAsync(Guid accountId, CancellationToken ct = default);
    void Add(Account account, AccountSettings settings);

    // Holds
    Task<AccountHold?> GetHoldAsync(Guid holdId, CancellationToken ct = default);
    Task<AccountHold?> GetHoldByTransactionIdAsync(Guid transactionId, CancellationToken ct = default);
    Task<decimal> SumActiveHoldsAsync(Guid accountId, CancellationToken ct = default);
    void Add(AccountHold hold);

    // Transactions
    Task<Transaction?> GetTransactionAsync(Guid transactionId, CancellationToken ct = default);
    Task<Transaction?> GetTransactionByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    /// <summary>Sum (as a positive number) of completed debits in [from, to) counted by the daily limit (BR-03).</summary>
    Task<decimal> SumCompletedDebitsAsync(Guid accountId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task<IReadOnlyList<(Transaction Transaction, Payment? Payment)>> ListByCompletedAtAsync(
        DateTimeOffset from, DateTimeOffset to, TransactionStatus? status, CancellationToken ct = default);
    void Add(Transaction transaction);

    // Payments
    Task<Payment?> GetPaymentAsync(Guid paymentId, CancellationToken ct = default);
    Task<Payment?> GetPaymentByIdempotencyKeyAsync(Guid createdById, string idempotencyKey, CancellationToken ct = default);
    void Add(Payment payment);

    // Customer replica
    Task<CustomerReplica?> GetCustomerReplicaAsync(Guid customerId, CancellationToken ct = default);
    void Add(CustomerReplica replica);

    // Login and SCA
    Task<OtpChallenge?> GetChallengeAsync(Guid challengeId, CancellationToken ct = default);
    Task<OtpChallenge?> GetChallengeByScaTokenHashAsync(string scaTokenHash, CancellationToken ct = default);
    Task<int> CountChallengesSinceAsync(Guid userId, OtpPurpose purpose, DateTimeOffset since, CancellationToken ct = default);
    void Add(OtpChallenge challenge);
    Task<Session?> GetSessionAsync(Guid sessionId, CancellationToken ct = default);
    Task<Session?> GetSessionByRefreshTokenHashAsync(string refreshTokenHash, CancellationToken ct = default);
    void Add(Session session);
    Task<UserDevice?> GetDeviceAsync(Guid userId, string deviceName, CancellationToken ct = default);
    void Add(UserDevice device);

    /// <summary>Inbox: returns false if this consumer already processed the event (idempotent consumers, §3.2).</summary>
    Task<bool> TryMarkEventProcessedAsync(Guid eventId, string consumer, CancellationToken ct = default);

    /// <summary>Saves all changes in one transaction. Throws VERSION_CONFLICT on an optimistic-locking conflict.</summary>
    Task SaveChangesAsync(CancellationToken ct = default);
}

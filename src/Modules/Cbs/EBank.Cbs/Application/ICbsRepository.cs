using EBank.BuildingBlocks.Audit;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>Filters of GET /api/v1/accounts/{id}/transactions (W-CBS-04). Amounts compare the absolute amount.</summary>
public sealed record HistoryFilter(
    DateTimeOffset? From, DateTimeOffset? To, TransactionType? Type, decimal? MinAmount, decimal? MaxAmount, string? Query);

/// <summary>
/// One row of an account's history, seen from that account (BR-11): an internal transfer is stored once on the source
/// account; for the recipient it is shown as a credit with the payer's IBAN as counterparty.
/// </summary>
public sealed record HistoryRow(
    Guid TransactionId, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, TransactionType Type,
    TransactionStatus Status, decimal Amount, string Currency, string? CounterpartyName, string? CounterpartyIban,
    string? CounterpartyCountry, decimal? Fee, decimal? FxRate, string? Purpose, Guid? PaymentId, Guid? ReferenceId);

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

    // Transaction history (CBS-03)
    Task<(IReadOnlyList<HistoryRow> Rows, int Total)> GetHistoryAsync(Guid accountId, HistoryFilter filter, int skip, int take, CancellationToken ct = default);

    // Payments (PAY-04 and scheduler)
    Task<(IReadOnlyList<Payment> Items, int Total)> ListPaymentsAsync(IReadOnlyCollection<Guid> accountIds, PaymentStatus? status, int skip, int take, CancellationToken ct = default);
    Task<IReadOnlyList<Payment>> ListExpiredPendingApprovalsAsync(DateTimeOffset now, CancellationToken ct = default);
    Task<IReadOnlyList<Payment>> ListDueAmlRetriesAsync(DateTimeOffset now, CancellationToken ct = default);
    Task<IReadOnlyList<AccountHold>> ListExpiredCardHoldsAsync(DateTimeOffset now, CancellationToken ct = default);
    Task<int> CountActiveHoldsAsync(Guid accountId, CancellationToken ct = default);

    // Customer replica by the individual user (mandate checks, F1 1A)
    Task<CustomerReplica?> GetIndividualReplicaByUserIdAsync(Guid userId, CancellationToken ct = default);

    // Mandates (CBS-02)
    Task<IReadOnlyList<AccountMandate>> ListActiveMandatesAsync(Guid accountId, CancellationToken ct = default);
    Task<AccountMandate?> GetActiveMandateAsync(Guid accountId, Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<AccountMandate>> ListActiveMandatesByUserAsync(Guid userId, CancellationToken ct = default);
    void Add(AccountMandate mandate);

    // Beneficiaries (PAY-05)
    Task<IReadOnlyList<Beneficiary>> ListBeneficiariesAsync(Guid customerId, string? search, CancellationToken ct = default);
    Task<Beneficiary?> GetBeneficiaryAsync(Guid id, CancellationToken ct = default);
    Task<Beneficiary?> GetBeneficiaryByIbanAsync(Guid customerId, string iban, CancellationToken ct = default);
    void Add(Beneficiary beneficiary);
    void Remove(Beneficiary beneficiary);

    // Exchange rates (BR-06)
    Task<IReadOnlyList<FxRate>> ListLatestFxRatesAsync(DateTimeOffset at, CancellationToken ct = default);
    Task<bool> FxRatesExistFromAsync(DateTimeOffset validFrom, CancellationToken ct = default);
    void Add(FxRate rate);

    // Employees and audit log (CBS-05)
    Task<EmployeeReplica?> GetEmployeeAsync(Guid userId, CancellationToken ct = default);
    void Add(AuditLogEntry entry);
    /// <summary>Audit entries of one entity: their Action ends with " {entityId}" (see <see cref="Audit"/>).</summary>
    Task<IReadOnlyList<AuditLogEntry>> ListAuditAsync(Guid entityId, int take, CancellationToken ct = default);

    /// <summary>Inbox: returns false if this consumer already processed the event (idempotent consumers, §3.2).</summary>
    Task<bool> TryMarkEventProcessedAsync(Guid eventId, string consumer, CancellationToken ct = default);

    /// <summary>Saves all changes in one transaction. Throws VERSION_CONFLICT on an optimistic-locking conflict.</summary>
    Task SaveChangesAsync(CancellationToken ct = default);
}

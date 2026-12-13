using EBank.Cbs.Contracts.Enums;

namespace EBank.Cbs.Domain;

// CBS data model (spec §8.8). Money is decimal(18,2). Version is the optimistic-locking column:
// every change to a balance or to the holds of an account increments Account.Version.

public sealed class Account
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Iban { get; set; } = string.Empty;
    public string Currency { get; set; } = "EUR";
    public decimal Balance { get; set; }
    public AccountType Type { get; set; }
    public AccountStatus Status { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public int Version { get; set; }
}

public sealed class AccountSettings
{
    /// <summary>BR-03 default: EUR 10,000 outgoing per account per calendar day.</summary>
    public const decimal DefaultDailyLimit = 10_000m;

    public Guid AccountId { get; set; }
    public decimal DailyLimit { get; set; } = DefaultDailyLimit;
    public bool DualSignatureRequired { get; set; }
}

public sealed class AccountHold
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    public HoldStatus Status { get; set; }
    public HoldReferenceType ReferenceType { get; set; }
    public Guid ReferenceId { get; set; }
    public Guid TransactionId { get; set; }
    /// <summary>Set only for card holds (§8.8).</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Transaction
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public TransactionType Type { get; set; }
    public TransactionStatus Status { get; set; }
    /// <summary>BR-11: negative for a debit, positive for a credit.</summary>
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    public Guid? ToAccountId { get; set; }
    public Guid? PaymentId { get; set; }
    public Guid? ReferenceId { get; set; }
    public string? CounterpartyName { get; set; }
    public string? CounterpartyIban { get; set; }
    public string? CounterpartyCountry { get; set; }
    /// <summary>BR-12: Idempotency-Key of postings and holds from Cards and Loans.</summary>
    public string? IdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class Payment
{
    public Guid Id { get; set; }
    public Guid CreatedById { get; set; }
    public Guid SourceAccountId { get; set; }
    public PaymentType Type { get; set; }
    public string BeneficiaryName { get; set; } = string.Empty;
    public string BeneficiaryIban { get; set; } = string.Empty;
    public string? BeneficiaryBic { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    public string Purpose { get; set; } = string.Empty;
    public decimal Fee { get; set; }
    /// <summary>Null when the payment and account currencies are the same.</summary>
    public decimal? FxRate { get; set; }
    public decimal TotalDebit { get; set; }
    /// <summary>Amount in EUR without markup (BR-14), used for SCA, AML and daily-limit thresholds.</summary>
    public decimal AmountEur { get; set; }
    public PaymentStatus Status { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public Guid? HoldId { get; set; }
    public Guid? TransactionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }

    /// <summary>W-CBS-05 "Save recipient": a Beneficiary is created when the payment is submitted (PAY-05).</summary>
    public bool SaveBeneficiary { get; set; }

    // Dual signature (PAY-04, F3, BR-07)
    public Guid? ApprovedById { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public string? RejectionReason { get; set; }

    // AML retries (BR-14): number of repeated screening calls and when the next one is due.
    public int AmlRetryCount { get; set; }
    public DateTimeOffset? NextAmlRetryAt { get; set; }
}

/// <summary>Corporate user rights on an account (CBS-02, F1 steps 3-4). One active mandate per (accountId, userId).</summary>
public sealed class AccountMandate
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }
    public Guid UserId { get; set; }
    public MandateRole Role { get; set; }
    public List<MandatePermission> Permissions { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Set when the mandate is removed; removed mandates are kept for the history.</summary>
    public DateTimeOffset? RemovedAt { get; set; }

    public bool Has(MandatePermission permission) => Permissions.Contains(permission);
}

/// <summary>Saved recipient (PAY-05). Unique per (customerId, iban).</summary>
public sealed class Beneficiary
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Iban { get; set; } = string.Empty;
    public string? SwiftBic { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Exchange rate (BR-06): 1 BaseCurrency = Rate QuoteCurrency, valid from ValidFrom.</summary>
public sealed class FxRate
{
    public Guid Id { get; set; }
    public string BaseCurrency { get; set; } = "EUR";
    public string QuoteCurrency { get; set; } = "EUR";
    public decimal Rate { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
}

/// <summary>Read-only copy of the Employee list (F6), loaded from the same default data as AML.</summary>
public sealed class EmployeeReplica
{
    public Guid UserId { get; set; }
    public string FullName { get; set; } = string.Empty;
    /// <summary>SUPPORT, COMPLIANCE, LOAN_OFFICER, ACCOUNTANT or ADMIN.</summary>
    public string Role { get; set; } = string.Empty;
}

/// <summary>Read-only copy of the CRM customer status, fed by CUSTOMER_ACTIVATED and CUSTOMER_STATUS_CHANGED (§8.4).</summary>
public sealed class CustomerReplica
{
    public Guid CustomerId { get; set; }
    public Guid UserId { get; set; }
    public bool IsLegalEntity { get; set; }
    /// <summary>CRM CustomerStatus value (PROSPECT, ONBOARDING, ACTIVE, RESTRICTED, BLOCKED, CLOSED).</summary>
    public string Status { get; set; } = string.Empty;
    /// <summary>KYC status value (NONE, IN_PROGRESS, APPROVED, REJECTED, EXPIRED).</summary>
    public string KycStatus { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class OtpChallenge
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    /// <summary>The customer returned by CRM at login. Null for operation challenges.</summary>
    public Guid? CustomerId { get; set; }
    public OtpPurpose Purpose { get; set; }
    public Guid? ReferenceId { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public OtpChallengeStatus Status { get; set; }
    public int Attempts { get; set; }
    public string? DeviceName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    /// <summary>Single-use scaToken issued after a verified operation challenge (F6).</summary>
    public string? ScaTokenHash { get; set; }
    public DateTimeOffset? ScaTokenExpiresAt { get; set; }
    public DateTimeOffset? ScaTokenUsedAt { get; set; }
}

public sealed class Session
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? CustomerId { get; set; }
    public string RefreshTokenHash { get; set; } = string.Empty;
    public string? DeviceName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastActivityAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
}

public sealed class UserDevice
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

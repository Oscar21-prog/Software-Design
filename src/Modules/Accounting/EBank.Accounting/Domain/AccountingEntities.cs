namespace EBank.Accounting.Domain;

public sealed class LedgerAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty; // e.g. "1010", "2010"
    public string Name { get; set; } = string.Empty;
    public LedgerAccountType Type { get; set; }
    public string Currency { get; set; } = "EUR";
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class PostingRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty; // e.g. "InternalTransfer", "CardRepayment", "CardCreditPurchase"
    public string SourceType { get; set; } = string.Empty; // CBS Transaction.Type or "CARD_CREDIT_PURCHASE"
    public Guid DebitAccountId { get; set; }
    public Guid CreditAccountId { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>
/// Spec §3.4 & LA-NFR-4: Append-only immutable ledger entry. Never updated or deleted.
/// </summary>
public sealed class LedgerEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TransactionId { get; set; }
    public Guid PostingRuleId { get; set; }
    public Guid LedgerAccountId { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public DateTimeOffset PostedAt { get; set; }
}

public sealed class ReconciliationRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateOnly ReconciliationDate { get; set; }
    public ReconciliationStatus Status { get; set; }
    public int PostedCount { get; set; }
    public int FlaggedCount { get; set; }
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    public string? ResolutionComment { get; set; }
    public Guid? ResolvedByEmployeeId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class FlaggedTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReconciliationRunId { get; set; }
    public Guid ExternalTransactionId { get; set; }
    public string SourceModule { get; set; } = string.Empty; // "CBS" or "CARDS"
    public string TransactionType { get; set; } = string.Empty;
    public decimal AmountEur { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public string Reason { get; set; } = string.Empty;
    public FlaggedTransactionStatus Status { get; set; } = FlaggedTransactionStatus.PENDING_RULE;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class AccountingAuditEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EmployeeId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public Guid EntityId { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

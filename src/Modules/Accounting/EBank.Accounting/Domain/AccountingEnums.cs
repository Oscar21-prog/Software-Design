namespace EBank.Accounting.Domain;

public enum LedgerAccountType
{
    ASSET,
    LIABILITY,
    EQUITY,
    REVENUE,
    EXPENSE
}

public enum ReconciliationStatus
{
    COMPLETED,
    DISCREPANCY,
    RESOLVED
}

public enum FlaggedTransactionStatus
{
    PENDING_RULE,
    POSTED,
    RESOLVED
}

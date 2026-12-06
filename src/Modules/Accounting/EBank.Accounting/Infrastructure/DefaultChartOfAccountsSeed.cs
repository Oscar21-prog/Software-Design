using EBank.Accounting.Domain;

namespace EBank.Accounting.Infrastructure;

public static class DefaultChartOfAccountsSeed
{
    public static readonly Guid CashNostroId = Guid.Parse("10000000-0000-0000-0000-000000001010");
    public static readonly Guid CardReceivableId = Guid.Parse("10000000-0000-0000-0000-000000001120");
    public static readonly Guid LoanReceivableId = Guid.Parse("10000000-0000-0000-0000-000000001210");
    public static readonly Guid CustomerDepositsId = Guid.Parse("20000000-0000-0000-0000-000000002010");
    public static readonly Guid CardNetworkSettlementId = Guid.Parse("20000000-0000-0000-0000-000000002120");
    public static readonly Guid InterbankClearingId = Guid.Parse("20000000-0000-0000-0000-000000002210");
    public static readonly Guid FeeAndInterestRevenueId = Guid.Parse("40000000-0000-0000-0000-000000004010");

    public static IReadOnlyList<LedgerAccount> GetAccounts(DateTimeOffset createdAt) =>
    [
        new() { Id = CashNostroId, Code = "1010", Name = "Central Bank & Nostro Cash", Type = LedgerAccountType.ASSET, Currency = "EUR", Active = true, CreatedAt = createdAt },
        new() { Id = CardReceivableId, Code = "1120", Name = "Cardholder Receivables", Type = LedgerAccountType.ASSET, Currency = "EUR", Active = true, CreatedAt = createdAt },
        new() { Id = LoanReceivableId, Code = "1210", Name = "Consumer Loan Receivables", Type = LedgerAccountType.ASSET, Currency = "EUR", Active = true, CreatedAt = createdAt },
        new() { Id = CustomerDepositsId, Code = "2010", Name = "Customer Account Liabilities", Type = LedgerAccountType.LIABILITY, Currency = "EUR", Active = true, CreatedAt = createdAt },
        new() { Id = CardNetworkSettlementId, Code = "2120", Name = "Card Network Settlement Payable", Type = LedgerAccountType.LIABILITY, Currency = "EUR", Active = true, CreatedAt = createdAt },
        new() { Id = InterbankClearingId, Code = "2210", Name = "SEPA / SWIFT Clearing", Type = LedgerAccountType.LIABILITY, Currency = "EUR", Active = true, CreatedAt = createdAt },
        new() { Id = FeeAndInterestRevenueId, Code = "4010", Name = "Banking Fees & Loan Interest Revenue", Type = LedgerAccountType.REVENUE, Currency = "EUR", Active = true, CreatedAt = createdAt }
    ];

    public static IReadOnlyList<PostingRule> GetPostingRules() =>
    [
        new() { Code = "InternalTransfer", SourceType = "INTERNAL", DebitAccountId = CustomerDepositsId, CreditAccountId = CustomerDepositsId, Active = true },
        new() { Code = "SepaTransfer", SourceType = "SEPA", DebitAccountId = CustomerDepositsId, CreditAccountId = InterbankClearingId, Active = true },
        new() { Code = "SwiftTransfer", SourceType = "SWIFT", DebitAccountId = CustomerDepositsId, CreditAccountId = CashNostroId, Active = true },
        new() { Code = "DebitCardPurchase", SourceType = "CARD", DebitAccountId = CustomerDepositsId, CreditAccountId = CardNetworkSettlementId, Active = true },
        new() { Code = "CardRepayment", SourceType = "CARD_REPAYMENT", DebitAccountId = CustomerDepositsId, CreditAccountId = CardReceivableId, Active = true },
        new() { Code = "CardCreditPurchase", SourceType = "CARD_CREDIT_PURCHASE", DebitAccountId = CardReceivableId, CreditAccountId = CardNetworkSettlementId, Active = true },
        new() { Code = "LoanInstallment", SourceType = "LOAN", DebitAccountId = CustomerDepositsId, CreditAccountId = LoanReceivableId, Active = true }
    ];
}

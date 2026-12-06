namespace EBank.Accounting.Contracts.External;

/// <summary>
/// Spec §10.3: GET /internal/cbs/transactions?from=&to=
/// </summary>
public sealed record CompletedCbsTransactionDto(
    Guid TransactionId,
    Guid AccountId,
    Guid? ToAccountId,
    string Type,       // INTERNAL, SEPA, SWIFT, CARD, CARD_REPAYMENT, LOAN
    string Direction,  // INCOMING, OUTGOING
    decimal Amount,    // Positive magnitude in EUR (or converted EUR amount)
    string Currency,
    DateTimeOffset CompletedAt
);

public interface ICbsTransactionsQueryApi
{
    Task<IReadOnlyList<CompletedCbsTransactionDto>> GetCompletedTransactionsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default);
}

/// <summary>
/// Spec §10.3 & §9.9.3: GET /internal/cards/credit-purchases?from=&to=
/// </summary>
public sealed record CompletedCreditCardPurchaseDto(
    Guid CardAuthorizationId,
    Guid CustomerId,
    Guid CardId,
    decimal AmountEur,
    string MerchantName,
    DateTimeOffset CompletedAt
);

public interface ICardsCreditPurchasesQueryApi
{
    Task<IReadOnlyList<CompletedCreditCardPurchaseDto>> GetCompletedCreditPurchasesAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default);
}

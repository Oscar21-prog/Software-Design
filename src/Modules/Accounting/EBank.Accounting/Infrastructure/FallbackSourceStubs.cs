using EBank.Accounting.Contracts.External;

namespace EBank.Accounting.Infrastructure;

/// <summary>
/// Decision D-011: Safe empty fallback stubs until CBS and Cards register their internal query adapters.
/// </summary>
public sealed class EmptyCbsTransactionsQueryStub : ICbsTransactionsQueryApi
{
    public Task<IReadOnlyList<CompletedCbsTransactionDto>> GetCompletedTransactionsAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CompletedCbsTransactionDto>>([]);
}

public sealed class EmptyCardsCreditPurchasesQueryStub : ICardsCreditPurchasesQueryApi
{
    public Task<IReadOnlyList<CompletedCreditCardPurchaseDto>> GetCompletedCreditPurchasesAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<CompletedCreditCardPurchaseDto>>([]);
}

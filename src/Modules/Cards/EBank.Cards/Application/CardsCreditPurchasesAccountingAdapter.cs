using EBank.Accounting.Contracts.External;

namespace EBank.Cards.Application;

public sealed class CardsCreditPurchasesAccountingAdapter(ICardsRepository repository)
    : ICardsCreditPurchasesQueryApi
{
    public async Task<IReadOnlyList<CompletedCreditCardPurchaseDto>> GetCompletedCreditPurchasesAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken ct = default)
    {
        var purchases = await repository.GetCompletedCreditPurchasesAsync(fromUtc, toUtc, ct);
        return purchases.Select(purchase =>
        {
            if (!string.Equals(purchase.Currency, "EUR", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Completed credit-card purchase {purchase.Id} has unsupported currency '{purchase.Currency}'.");

            var completedAt = purchase.CompletedAt
                ?? throw new InvalidOperationException(
                    $"Completed credit-card purchase {purchase.Id} has no completion timestamp.");

            return new CompletedCreditCardPurchaseDto(
                purchase.Id,
                purchase.CustomerId,
                purchase.CardId,
                purchase.FinalAmount ?? purchase.Amount,
                purchase.MerchantName,
                completedAt);
        }).ToArray();
    }
}

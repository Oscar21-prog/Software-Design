using EBank.Cards.Contracts.Enums;
using EBank.Cards.Contracts.Internal;

namespace EBank.Cards.Application;

public sealed class CardsInternalApi(ICardsRepository repository) : ICardsInternalApi
{
    public async Task<IReadOnlyList<CustomerCardResponse>> GetCustomerCardsAsync(
        Guid customerId,
        CancellationToken ct = default)
    {
        var cards = await repository.ListCardsAsync(customerId, ct);
        return cards.Select(card => new CustomerCardResponse(
            card.Id,
            card.Type,
            card.Last4,
            card.Status,
            card.ExpiresAt)).ToArray();
    }

    public async Task<IReadOnlyList<CompletedCreditPurchaseResponse>> GetCompletedCreditPurchasesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct = default)
    {
        var purchases = await repository.GetCompletedCreditPurchasesAsync(from, to, ct);
        return purchases.Select(purchase => new CompletedCreditPurchaseResponse(
            purchase.Id,
            purchase.CardId,
            purchase.CustomerId,
            (purchase.FinalAmount ?? purchase.Amount).ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            purchase.Currency,
            purchase.CompletedAt ?? purchase.CreatedAt)).ToArray();
    }
}

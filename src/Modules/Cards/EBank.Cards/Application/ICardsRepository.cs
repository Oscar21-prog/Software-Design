using EBank.Cards.Domain;

namespace EBank.Cards.Application;

public interface ICardsRepository
{
    Task<CardOrder?> GetOrderByIdempotencyKeyAsync(Guid customerId, string idempotencyKey, CancellationToken ct = default);
    Task<Card?> GetCardAsync(Guid customerId, Guid cardId, CancellationToken ct = default);
    Task<IReadOnlyList<Card>> ListCardsAsync(Guid customerId, CancellationToken ct = default);
    void Add(Card card, CardLimit limit, CardOrder order);
    Task SaveChangesAsync(CancellationToken ct = default);
}

using EBank.Cards.Application;
using EBank.Cards.Domain;
using Microsoft.EntityFrameworkCore;

namespace EBank.Cards.Infrastructure;

public sealed class EfCardsRepository(CardsDbContext db) : ICardsRepository
{
    public Task<CardOrder?> GetOrderByIdempotencyKeyAsync(
        Guid customerId,
        string idempotencyKey,
        CancellationToken ct = default) =>
        db.CardOrders.SingleOrDefaultAsync(
            order => order.CustomerId == customerId && order.IdempotencyKey == idempotencyKey, ct);

    public Task<Card?> GetCardAsync(Guid customerId, Guid cardId, CancellationToken ct = default) =>
        db.Cards.Include(card => card.Limit)
            .SingleOrDefaultAsync(card => card.CustomerId == customerId && card.Id == cardId, ct);

    public async Task<IReadOnlyList<Card>> ListCardsAsync(Guid customerId, CancellationToken ct = default) =>
        await db.Cards.Include(card => card.Limit)
            .Where(card => card.CustomerId == customerId)
            .OrderByDescending(card => card.IssuedAt)
            .ToListAsync(ct);

    public void Add(Card card, CardLimit limit, CardOrder order)
    {
        db.Cards.Add(card);
        db.CardLimits.Add(limit);
        db.CardOrders.Add(order);
    }

    public Task SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}

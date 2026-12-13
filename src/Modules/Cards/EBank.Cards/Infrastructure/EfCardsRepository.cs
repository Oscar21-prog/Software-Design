using EBank.Cards.Application;
using EBank.Cards.Domain;
using EBank.Cards.Contracts.Enums;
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

    public Task<Card?> GetCardByPanHashAsync(string panHash, CancellationToken ct = default) =>
        db.Cards.Include(card => card.Limit)
            .SingleOrDefaultAsync(card => card.PanHash == panHash, ct);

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

    public void Add(CardOrder order) => db.CardOrders.Add(order);

    public void Add(CardAuthorization authorization) => db.CardAuthorizations.Add(authorization);
    public void Add(CardRepayment repayment) => db.CardRepayments.Add(repayment);

    public Task<CardAuthorization?> GetAuthorizationByNetworkRequestIdAsync(string networkRequestId, CancellationToken ct = default) =>
        db.CardAuthorizations.SingleOrDefaultAsync(item => item.NetworkRequestId == networkRequestId, ct);

    public Task<CardAuthorization?> GetAuthorizationAsync(Guid authorizationId, CancellationToken ct = default) =>
        db.CardAuthorizations.SingleOrDefaultAsync(item => item.Id == authorizationId, ct);

    public Task<CardRepayment?> GetRepaymentAsync(Guid cardId, Guid repaymentId, CancellationToken ct = default) =>
        db.CardRepayments.SingleOrDefaultAsync(item => item.CardId == cardId && item.Id == repaymentId, ct);

    public Task<CardRepayment?> GetRepaymentByIdempotencyKeyAsync(Guid customerId, string idempotencyKey, CancellationToken ct = default) =>
        db.CardRepayments.SingleOrDefaultAsync(item => item.CustomerId == customerId && item.IdempotencyKey == idempotencyKey, ct);

    public async Task<decimal> GetDailyApprovedAndCompletedAmountAsync(
        Guid cardId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct = default) =>
        await db.CardAuthorizations
            .Where(item => item.CardId == cardId
                && item.CreatedAt >= from
                && item.CreatedAt < to
                && (item.Status == AuthorizationStatus.APPROVED || item.Status == AuthorizationStatus.COMPLETED))
            .SumAsync(item => item.Status == AuthorizationStatus.COMPLETED
                ? item.FinalAmount ?? item.Amount
                : item.Amount, ct);

    public async Task<IReadOnlyList<Card>> GetCardsWithExpiredStatusAsync(DateOnly today, CancellationToken ct = default) =>
        await db.Cards
            .Where(card => card.Status != CardStatus.EXPIRED
                && card.Status != CardStatus.PERM_BLOCKED
                && card.Status != CardStatus.CANCELLED
                && card.ExpiresAt < today)
            .Include(card => card.Limit)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CardAuthorization>> GetExpiredAuthorizationsAsync(
        DateTimeOffset expiredAt,
        CancellationToken ct = default) =>
        await db.CardAuthorizations
            .Where(item => item.Status == AuthorizationStatus.APPROVED
                && item.CreatedAt.AddDays(7) <= expiredAt)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CardAuthorization>> GetCompletedCreditPurchasesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken ct = default) =>
        await db.CardAuthorizations
            .Where(item => item.Status == AuthorizationStatus.COMPLETED
                && item.Currency == "EUR"
                && item.CompletedAt >= from
                && item.CompletedAt < to
                && db.Cards.Any(card => card.Id == item.CardId && card.Type == CardType.CREDIT))
            .ToListAsync(ct);

    public Task SaveChangesAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);
}

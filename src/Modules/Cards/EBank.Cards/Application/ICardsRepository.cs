using EBank.Cards.Domain;

namespace EBank.Cards.Application;

public interface ICardsRepository
{
    Task<CardOrder?> GetOrderByIdempotencyKeyAsync(Guid customerId, string idempotencyKey, CancellationToken ct = default);
    Task<Card?> GetCardAsync(Guid customerId, Guid cardId, CancellationToken ct = default);
    Task<Card?> GetCardByPanHashAsync(string panHash, CancellationToken ct = default);
    Task<IReadOnlyList<Card>> ListCardsAsync(Guid customerId, CancellationToken ct = default);
    void Add(Card card, CardLimit limit, CardOrder order);
    void Add(CardOrder order);
    void Add(CardAuthorization authorization);
    void Add(CardRepayment repayment);
    Task<CardAuthorization?> GetAuthorizationByNetworkRequestIdAsync(string networkRequestId, CancellationToken ct = default);
    Task<CardAuthorization?> GetAuthorizationAsync(Guid authorizationId, CancellationToken ct = default);
    Task<CardRepayment?> GetRepaymentAsync(Guid cardId, Guid repaymentId, CancellationToken ct = default);
    Task<CardRepayment?> GetRepaymentByIdempotencyKeyAsync(Guid customerId, string idempotencyKey, CancellationToken ct = default);
    Task<decimal> GetDailyApprovedAndCompletedAmountAsync(Guid cardId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task<IReadOnlyList<Card>> GetCardsWithExpiredStatusAsync(DateOnly today, CancellationToken ct = default);
    Task<IReadOnlyList<CardAuthorization>> GetExpiredAuthorizationsAsync(DateTimeOffset expiredAt, CancellationToken ct = default);
    Task<IReadOnlyList<CardAuthorization>> GetCompletedCreditPurchasesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

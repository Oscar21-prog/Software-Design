using EBank.Accounting.Contracts.External;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;

namespace EBank.Cbs.Application;

/// <summary>
/// GET /internal/cbs/transactions for the Accounting end-of-day batch (spec §10.4.2, ACC-01).
/// Accounting reads CBS through its own interface; it is registered here so the batch gets real data
/// instead of Accounting's empty fallback stub. Amounts are sent as a positive EUR value.
/// </summary>
public sealed class AccountingTransactionsSource(ICbsInternalApi cbs, PricingService pricing) : ICbsTransactionsQueryApi
{
    public async Task<IReadOnlyList<CompletedCbsTransactionDto>> GetCompletedTransactionsAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default)
    {
        var items = await cbs.GetTransactionsAsync(new TransactionQuery(fromUtc, toUtc, TransactionStatus.COMPLETED), ct);
        var result = new List<CompletedCbsTransactionDto>(items.Count);
        foreach (var t in items)
        {
            var eur = await pricing.ToEurAsync(Math.Abs(t.Amount), t.Currency, ct);
            result.Add(new CompletedCbsTransactionDto(
                t.Id,
                t.AccountId,
                t.ToAccountId,
                t.Type.ToString(),
                t.Amount < 0 ? "OUTGOING" : "INCOMING",
                eur,
                "EUR",
                t.CompletedAt ?? t.CreatedAt));
        }
        return result;
    }
}

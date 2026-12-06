using EBank.Accounting.Contracts.Events;
using EBank.Accounting.Contracts.External;
using EBank.Accounting.Domain;
using EBank.Accounting.Infrastructure;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using Microsoft.EntityFrameworkCore;

namespace EBank.Accounting.Application;

public sealed class EndOfDayPostingService(
    AccountingDbContext db,
    ICbsTransactionsQueryApi cbsTransactions,
    ICardsCreditPurchasesQueryApi cardPurchases,
    IEventBus eventBus,
    IClock clock)
{
    private static readonly TimeZoneInfo VilniusTz = ResolveVilniusTimeZone();

    private static TimeZoneInfo ResolveVilniusTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Vilnius"); }
        catch { return TimeZoneInfo.Utc; }
    }

    /// <summary>
    /// Converts a calendar date in Europe/Vilnius (00:00:00 to next day 00:00:00) into UTC bounds (§10.4.2).
    /// </summary>
    public static (DateTimeOffset FromUtc, DateTimeOffset ToUtc) GetVilniusDayUtcWindow(DateOnly date)
    {
        var localStart = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var localEnd = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

        var fromUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart, VilniusTz), TimeSpan.Zero);
        var toUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localEnd, VilniusTz), TimeSpan.Zero);
        return (fromUtc, toUtc);
    }

    public async Task EnsureSeededAsync(CancellationToken ct = default)
    {
        if (!await db.LedgerAccounts.AnyAsync(ct))
        {
            db.LedgerAccounts.AddRange(DefaultChartOfAccountsSeed.GetAccounts(clock.UtcNow));
            await db.SaveChangesAsync(ct);
        }

        if (!await db.PostingRules.AnyAsync(ct))
        {
            db.PostingRules.AddRange(DefaultChartOfAccountsSeed.GetPostingRules());
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Spec §10.4.2 (ACC-01 & ACC-03): Collects completed CBS transactions and completed credit-card
    /// purchases for the target Europe/Vilnius calendar date and posts balanced double-entry ledger rows.
    /// </summary>
    public async Task<ReconciliationRun> RunEndOfDayAsync(DateOnly reconciliationDate, CancellationToken ct = default)
    {
        await EnsureSeededAsync(ct);

        var (fromUtc, toUtc) = GetVilniusDayUtcWindow(reconciliationDate);
        var cbsItems = await cbsTransactions.GetCompletedTransactionsAsync(fromUtc, toUtc, ct);
        var cardItems = await cardPurchases.GetCompletedCreditPurchasesAsync(fromUtc, toUtc, ct);

        var rules = await db.PostingRules.AsNoTracking()
            .Where(r => r.Active)
            .ToDictionaryAsync(r => r.SourceType.ToUpperInvariant(), ct);

        var existingTxIds = await db.LedgerEntries.AsNoTracking()
            .Select(e => e.TransactionId)
            .Distinct()
            .ToHashSetAsync(ct);

        var now = clock.UtcNow;
        var run = new ReconciliationRun
        {
            ReconciliationDate = reconciliationDate,
            Status = ReconciliationStatus.COMPLETED,
            CreatedAt = now
        };
        db.ReconciliationRuns.Add(run);

        decimal totalDebit = 0m;
        decimal totalCredit = 0m;
        int postedCount = 0;
        var newFlagged = new List<FlaggedTransaction>();

        // 1. Process CBS completed transactions
        foreach (var tx in cbsItems)
        {
            if (existingTxIds.Contains(tx.TransactionId))
                continue;

            var amount = Math.Round(Math.Abs(tx.Amount), 2, MidpointRounding.ToEven);
            if (amount <= 0m)
                continue;

            var ruleKey = tx.Type.Trim().ToUpperInvariant();
            if (!rules.TryGetValue(ruleKey, out var rule))
            {
                newFlagged.Add(new FlaggedTransaction
                {
                    ReconciliationRunId = run.Id,
                    ExternalTransactionId = tx.TransactionId,
                    SourceModule = "CBS",
                    TransactionType = tx.Type,
                    AmountEur = amount,
                    CompletedAt = tx.CompletedAt,
                    Reason = $"NO_POSTING_RULE_FOR_{ruleKey}",
                    Status = FlaggedTransactionStatus.PENDING_RULE,
                    CreatedAt = now
                });
                continue;
            }

            AddDoubleEntry(tx.TransactionId, rule, amount, now);
            existingTxIds.Add(tx.TransactionId);
            totalDebit += amount;
            totalCredit += amount;
            postedCount++;
        }

        // 2. Process Cards completed credit-card purchases (§9.9.3 & §10.4.2)
        foreach (var cp in cardItems)
        {
            if (existingTxIds.Contains(cp.CardAuthorizationId))
                continue;

            var amount = Math.Round(Math.Abs(cp.AmountEur), 2, MidpointRounding.ToEven);
            if (amount <= 0m)
                continue;

            if (!rules.TryGetValue("CARD_CREDIT_PURCHASE", out var rule))
            {
                newFlagged.Add(new FlaggedTransaction
                {
                    ReconciliationRunId = run.Id,
                    ExternalTransactionId = cp.CardAuthorizationId,
                    SourceModule = "CARDS",
                    TransactionType = "CARD_CREDIT_PURCHASE",
                    AmountEur = amount,
                    CompletedAt = cp.CompletedAt,
                    Reason = "NO_POSTING_RULE_FOR_CARD_CREDIT_PURCHASE",
                    Status = FlaggedTransactionStatus.PENDING_RULE,
                    CreatedAt = now
                });
                continue;
            }

            AddDoubleEntry(cp.CardAuthorizationId, rule, amount, now);
            existingTxIds.Add(cp.CardAuthorizationId);
            totalDebit += amount;
            totalCredit += amount;
            postedCount++;
        }

        run.PostedCount = postedCount;
        run.FlaggedCount = newFlagged.Count;
        run.TotalDebit = totalDebit;
        run.TotalCredit = totalCredit;

        var isBalanced = totalDebit == totalCredit;
        if (!isBalanced || newFlagged.Count > 0)
        {
            run.Status = ReconciliationStatus.DISCREPANCY;
            db.FlaggedTransactions.AddRange(newFlagged);
        }

        await db.SaveChangesAsync(ct);

        // Publish RECONCILIATION_DISCREPANCY (§10.8.3) for each flagged item or balance mismatch
        if (run.Status == ReconciliationStatus.DISCREPANCY)
        {
            if (newFlagged.Count == 0)
            {
                await eventBus.PublishAsync("Accounting", new ReconciliationDiscrepancyEvent(
                    run.Id,
                    reconciliationDate,
                    "ACCOUNTING",
                    null,
                    totalDebit.ToString("F2"),
                    totalCredit.ToString("F2"),
                    "DEBIT_CREDIT_TOTAL_MISMATCH",
                    now
                ), ct);
            }
            else
            {
                foreach (var flagged in newFlagged)
                {
                    await eventBus.PublishAsync("Accounting", new ReconciliationDiscrepancyEvent(
                        flagged.Id,
                        reconciliationDate,
                        flagged.SourceModule,
                        flagged.ExternalTransactionId,
                        flagged.AmountEur.ToString("F2"),
                        "0.00",
                        flagged.Reason,
                        now
                    ), ct);
                }
            }
        }

        return run;
    }

    private void AddDoubleEntry(Guid transactionId, PostingRule rule, decimal amount, DateTimeOffset postedAt)
    {
        // LA-NFR-2: Every posted transaction gets a balanced debit and credit entry
        db.LedgerEntries.Add(new LedgerEntry
        {
            TransactionId = transactionId,
            PostingRuleId = rule.Id,
            LedgerAccountId = rule.DebitAccountId,
            Debit = amount,
            Credit = 0m,
            PostedAt = postedAt
        });

        db.LedgerEntries.Add(new LedgerEntry
        {
            TransactionId = transactionId,
            PostingRuleId = rule.Id,
            LedgerAccountId = rule.CreditAccountId,
            Debit = 0m,
            Credit = amount,
            PostedAt = postedAt
        });
    }
}

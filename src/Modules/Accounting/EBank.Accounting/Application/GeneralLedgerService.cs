using EBank.Accounting.Domain;
using EBank.Accounting.Infrastructure;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Time;
using Microsoft.EntityFrameworkCore;

namespace EBank.Accounting.Application;

public sealed record LedgerEntryDto(
    Guid Id,
    Guid TransactionId,
    Guid LedgerAccountId,
    string AccountCode,
    string AccountName,
    string Debit,
    string Credit,
    DateTimeOffset PostedAt
);

public sealed record LedgerEntriesPageDto(
    IReadOnlyList<LedgerEntryDto> Items,
    string TotalDebit,
    string TotalCredit,
    int Page,
    int Size,
    int TotalItems
);

public sealed record FlaggedTransactionDto(
    Guid Id,
    Guid ExternalTransactionId,
    string SourceModule,
    string TransactionType,
    string AmountEur,
    string Reason,
    string Status,
    DateTimeOffset CompletedAt
);

public sealed record ReconciliationRunDto(
    Guid Id,
    DateOnly ReconciliationDate,
    string Status,
    int PostedCount,
    int FlaggedCount,
    string TotalDebit,
    string TotalCredit,
    string? ResolutionComment,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    IReadOnlyList<FlaggedTransactionDto> FlaggedTransactions
);

public sealed record ResolveDiscrepancyRequest(string? Comment);

public sealed record LedgerAccountDto(
    Guid Id,
    string Code,
    string Name,
    string Type,
    string Currency,
    bool Active
);

public sealed record CreateLedgerAccountRequest(
    string? Code,
    string? Name,
    string? Type,
    string? Currency
);

public sealed record UpdateLedgerAccountRequest(
    string? Name,
    bool? Active
);

public sealed record CreatePostingRuleRequest(
    string? Code,
    string? SourceType,
    Guid DebitAccountId,
    Guid CreditAccountId
);

public sealed record ReportLineDto(
    string AccountCode,
    string AccountName,
    string AccountType,
    string DebitTotal,
    string CreditTotal,
    string NetBalance
);

public sealed record FinancialReportDto(
    string ReportType,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<ReportLineDto> Lines,
    string TotalDebit,
    string TotalCredit,
    DateTimeOffset GeneratedAt
);

public sealed class GeneralLedgerService(
    AccountingDbContext db,
    EndOfDayPostingService eodService,
    IClock clock)
{
    public async Task<LedgerEntriesPageDto> GetEntriesAsync(
        DateOnly? from,
        DateOnly? to,
        Guid? ledgerAccountId,
        int page = 0,
        int size = 50,
        CancellationToken ct = default)
    {
        await eodService.EnsureSeededAsync(ct);

        var query = db.LedgerEntries.AsNoTracking().AsQueryable();

        if (ledgerAccountId.HasValue)
            query = query.Where(x => x.LedgerAccountId == ledgerAccountId.Value);

        if (from.HasValue)
        {
            var (fromUtc, _) = EndOfDayPostingService.GetVilniusDayUtcWindow(from.Value);
            query = query.Where(x => x.PostedAt >= fromUtc);
        }

        if (to.HasValue)
        {
            var (_, toUtc) = EndOfDayPostingService.GetVilniusDayUtcWindow(to.Value);
            query = query.Where(x => x.PostedAt < toUtc);
        }

        var totalItems = await query.CountAsync(ct);
        var totalDebit = await query.SumAsync(x => (decimal?)x.Debit, ct) ?? 0m;
        var totalCredit = await query.SumAsync(x => (decimal?)x.Credit, ct) ?? 0m;

        var accounts = await db.LedgerAccounts.AsNoTracking()
            .ToDictionaryAsync(a => a.Id, ct);

        var rows = await query
            .OrderByDescending(x => x.PostedAt)
            .ThenBy(x => x.Id)
            .Skip(Math.Max(0, page) * Math.Clamp(size, 1, 200))
            .Take(Math.Clamp(size, 1, 200))
            .ToListAsync(ct);

        var items = rows.Select(e =>
        {
            accounts.TryGetValue(e.LedgerAccountId, out var acc);
            return new LedgerEntryDto(
                e.Id,
                e.TransactionId,
                e.LedgerAccountId,
                acc?.Code ?? "UNKNOWN",
                acc?.Name ?? "Unknown Account",
                e.Debit.ToString("F2"),
                e.Credit.ToString("F2"),
                e.PostedAt);
        }).ToList();

        return new LedgerEntriesPageDto(
            items,
            totalDebit.ToString("F2"),
            totalCredit.ToString("F2"),
            page,
            size,
            totalItems);
    }

    public async Task<IReadOnlyList<ReconciliationRunDto>> GetDiscrepanciesAsync(CancellationToken ct = default)
    {
        var runs = await db.ReconciliationRuns.AsNoTracking()
            .Where(r => r.Status == ReconciliationStatus.DISCREPANCY || r.FlaggedCount > 0)
            .OrderByDescending(r => r.ReconciliationDate)
            .ToListAsync(ct);

        var runIds = runs.Select(r => r.Id).ToList();
        var flaggedByRun = await db.FlaggedTransactions.AsNoTracking()
            .Where(f => runIds.Contains(f.ReconciliationRunId))
            .ToListAsync(ct);

        return runs.Select(r => new ReconciliationRunDto(
            r.Id,
            r.ReconciliationDate,
            r.Status.ToString(),
            r.PostedCount,
            r.FlaggedCount,
            r.TotalDebit.ToString("F2"),
            r.TotalCredit.ToString("F2"),
            r.ResolutionComment,
            r.CreatedAt,
            r.ResolvedAt,
            flaggedByRun
                .Where(f => f.ReconciliationRunId == r.Id)
                .Select(f => new FlaggedTransactionDto(
                    f.Id,
                    f.ExternalTransactionId,
                    f.SourceModule,
                    f.TransactionType,
                    f.AmountEur.ToString("F2"),
                    f.Reason,
                    f.Status.ToString(),
                    f.CompletedAt))
                .ToList()
        )).ToList();
    }

    public async Task<FlaggedTransactionDto> RetryFlaggedPostingAsync(
        Guid flaggedId, Guid employeeId, CancellationToken ct = default)
    {
        var flagged = await db.FlaggedTransactions.FirstOrDefaultAsync(x => x.Id == flaggedId, ct)
            ?? throw new EBankException("NOT_FOUND", $"Flagged posting '{flaggedId}' was not found.", 404);

        if (flagged.Status == FlaggedTransactionStatus.POSTED)
        {
            return new FlaggedTransactionDto(
                flagged.Id, flagged.ExternalTransactionId, flagged.SourceModule,
                flagged.TransactionType, flagged.AmountEur.ToString("F2"),
                flagged.Reason, flagged.Status.ToString(), flagged.CompletedAt);
        }

        var ruleKey = flagged.TransactionType.Trim().ToUpperInvariant();
        var rule = await db.PostingRules.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Active && r.SourceType.ToUpper() == ruleKey, ct)
            ?? throw new EBankException("NO_POSTING_RULE", $"Still no active posting rule configured for '{ruleKey}'.", 422);

        var now = clock.UtcNow;
        var alreadyPosted = await db.LedgerEntries.AnyAsync(e => e.TransactionId == flagged.ExternalTransactionId, ct);
        if (!alreadyPosted)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                TransactionId = flagged.ExternalTransactionId,
                PostingRuleId = rule.Id,
                LedgerAccountId = rule.DebitAccountId,
                Debit = flagged.AmountEur,
                Credit = 0m,
                PostedAt = now
            });
            db.LedgerEntries.Add(new LedgerEntry
            {
                TransactionId = flagged.ExternalTransactionId,
                PostingRuleId = rule.Id,
                LedgerAccountId = rule.CreditAccountId,
                Debit = 0m,
                Credit = flagged.AmountEur,
                PostedAt = now
            });
        }

        flagged.Status = FlaggedTransactionStatus.POSTED;
        flagged.ResolvedAt = now;

        var run = await db.ReconciliationRuns.FirstOrDefaultAsync(r => r.Id == flagged.ReconciliationRunId, ct);
        if (run is not null)
        {
            run.PostedCount += 1;
            run.TotalDebit += flagged.AmountEur;
            run.TotalCredit += flagged.AmountEur;
        }

        db.AuditEntries.Add(new AccountingAuditEntry
        {
            EmployeeId = employeeId,
            Action = "POSTING_RETRIED",
            EntityType = nameof(FlaggedTransaction),
            EntityId = flagged.Id,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);

        return new FlaggedTransactionDto(
            flagged.Id, flagged.ExternalTransactionId, flagged.SourceModule,
            flagged.TransactionType, flagged.AmountEur.ToString("F2"),
            flagged.Reason, flagged.Status.ToString(), flagged.CompletedAt);
    }

    public async Task<ReconciliationRunDto> ResolveDiscrepancyAsync(
        Guid runId, ResolveDiscrepancyRequest req, Guid employeeId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Comment))
        {
            throw new EBankException("COMMENT_REQUIRED", "A comment is required before resolving a discrepancy.", 422);
        }

        var run = await db.ReconciliationRuns.FirstOrDefaultAsync(r => r.Id == runId, ct)
            ?? throw new EBankException("NOT_FOUND", $"Reconciliation run '{runId}' was not found.", 404);

        var now = clock.UtcNow;
        run.Status = ReconciliationStatus.RESOLVED;
        run.ResolutionComment = req.Comment.Trim();
        run.ResolvedByEmployeeId = employeeId;
        run.ResolvedAt = now;

        var pendingFlags = await db.FlaggedTransactions
            .Where(f => f.ReconciliationRunId == runId && f.Status == FlaggedTransactionStatus.PENDING_RULE)
            .ToListAsync(ct);
        foreach (var f in pendingFlags)
        {
            f.Status = FlaggedTransactionStatus.RESOLVED;
            f.ResolvedAt = now;
        }

        db.AuditEntries.Add(new AccountingAuditEntry
        {
            EmployeeId = employeeId,
            Action = "DISCREPANCY_RESOLVED",
            EntityType = nameof(ReconciliationRun),
            EntityId = run.Id,
            Comment = run.ResolutionComment,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);

        var allFlags = await db.FlaggedTransactions.AsNoTracking()
            .Where(f => f.ReconciliationRunId == runId)
            .ToListAsync(ct);

        return new ReconciliationRunDto(
            run.Id,
            run.ReconciliationDate,
            run.Status.ToString(),
            run.PostedCount,
            run.FlaggedCount,
            run.TotalDebit.ToString("F2"),
            run.TotalCredit.ToString("F2"),
            run.ResolutionComment,
            run.CreatedAt,
            run.ResolvedAt,
            allFlags.Select(f => new FlaggedTransactionDto(
                f.Id, f.ExternalTransactionId, f.SourceModule, f.TransactionType,
                f.AmountEur.ToString("F2"), f.Reason, f.Status.ToString(), f.CompletedAt)).ToList());
    }

    public async Task<FinancialReportDto> GenerateReportAsync(
        string rawType, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        await eodService.EnsureSeededAsync(ct);

        var reportType = rawType.Trim().ToUpperInvariant();
        if (reportType is not ("TRIAL_BALANCE" or "BALANCE_SHEET" or "INCOME_STATEMENT"))
        {
            throw new EBankException("NOT_FOUND", $"Unknown financial report type '{rawType}'.", 404);
        }

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var effectiveFrom = from ?? today.AddDays(-30);
        var effectiveTo = to ?? today;

        var (fromUtc, _) = EndOfDayPostingService.GetVilniusDayUtcWindow(effectiveFrom);
        var (_, toUtc) = EndOfDayPostingService.GetVilniusDayUtcWindow(effectiveTo);

        var accounts = await db.LedgerAccounts.AsNoTracking().OrderBy(a => a.Code).ToListAsync(ct);
        var entries = await db.LedgerEntries.AsNoTracking()
            .Where(e => e.PostedAt >= fromUtc && e.PostedAt < toUtc)
            .ToListAsync(ct);

        var filteredAccounts = reportType switch
        {
            "BALANCE_SHEET" => accounts.Where(a => a.Type is LedgerAccountType.ASSET or LedgerAccountType.LIABILITY or LedgerAccountType.EQUITY),
            "INCOME_STATEMENT" => accounts.Where(a => a.Type is LedgerAccountType.REVENUE or LedgerAccountType.EXPENSE),
            _ => accounts
        };

        var lines = new List<ReportLineDto>();
        decimal grandDebit = 0m;
        decimal grandCredit = 0m;

        foreach (var acc in filteredAccounts)
        {
            var accEntries = entries.Where(e => e.LedgerAccountId == acc.Id).ToList();
            var debit = accEntries.Sum(e => e.Debit);
            var credit = accEntries.Sum(e => e.Credit);
            var net = acc.Type is LedgerAccountType.ASSET or LedgerAccountType.EXPENSE
                ? debit - credit
                : credit - debit;

            grandDebit += debit;
            grandCredit += credit;

            lines.Add(new ReportLineDto(
                acc.Code,
                acc.Name,
                acc.Type.ToString(),
                debit.ToString("F2"),
                credit.ToString("F2"),
                net.ToString("F2")));
        }

        return new FinancialReportDto(
            reportType,
            effectiveFrom,
            effectiveTo,
            lines,
            grandDebit.ToString("F2"),
            grandCredit.ToString("F2"),
            clock.UtcNow);
    }

    public async Task<IReadOnlyList<LedgerAccountDto>> GetAccountsAsync(CancellationToken ct = default)
    {
        await eodService.EnsureSeededAsync(ct);
        return await db.LedgerAccounts.AsNoTracking()
            .OrderBy(a => a.Code)
            .Select(a => new LedgerAccountDto(a.Id, a.Code, a.Name, a.Type.ToString(), a.Currency, a.Active))
            .ToListAsync(ct);
    }

    public async Task<LedgerAccountDto> CreateAccountAsync(
        CreateLedgerAccountRequest req, Guid employeeId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Code)
            || string.IsNullOrWhiteSpace(req.Name)
            || string.IsNullOrWhiteSpace(req.Type)
            || !Enum.TryParse<LedgerAccountType>(req.Type, ignoreCase: true, out var accType)
            || !Enum.IsDefined(accType))
        {
            throw new EBankException("VALIDATION_ERROR", "code, name and valid type (ASSET, LIABILITY, EQUITY, REVENUE, EXPENSE) are required.", 400);
        }

        var code = req.Code.Trim().ToUpperInvariant();
        if (await db.LedgerAccounts.AnyAsync(a => a.Code == code, ct))
        {
            throw new EBankException("DUPLICATE_ACCOUNT_CODE", $"Ledger account code '{code}' already exists.", 409);
        }

        var now = clock.UtcNow;
        var entity = new LedgerAccount
        {
            Code = code,
            Name = req.Name.Trim(),
            Type = accType,
            Currency = string.IsNullOrWhiteSpace(req.Currency) ? "EUR" : req.Currency.Trim().ToUpperInvariant(),
            Active = true,
            CreatedAt = now
        };
        db.LedgerAccounts.Add(entity);
        db.AuditEntries.Add(new AccountingAuditEntry
        {
            EmployeeId = employeeId,
            Action = "LEDGER_ACCOUNT_CREATED",
            EntityType = nameof(LedgerAccount),
            EntityId = entity.Id,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);
        return new LedgerAccountDto(entity.Id, entity.Code, entity.Name, entity.Type.ToString(), entity.Currency, entity.Active);
    }

    public async Task<LedgerAccountDto> UpdateAccountAsync(
        Guid id, UpdateLedgerAccountRequest req, Guid employeeId, CancellationToken ct = default)
    {
        var entity = await db.LedgerAccounts.FirstOrDefaultAsync(a => a.Id == id, ct)
            ?? throw new EBankException("NOT_FOUND", $"Ledger account '{id}' was not found.", 404);

        if (!string.IsNullOrWhiteSpace(req.Name))
            entity.Name = req.Name.Trim();
        if (req.Active.HasValue)
            entity.Active = req.Active.Value;

        db.AuditEntries.Add(new AccountingAuditEntry
        {
            EmployeeId = employeeId,
            Action = "LEDGER_ACCOUNT_UPDATED",
            EntityType = nameof(LedgerAccount),
            EntityId = entity.Id,
            CreatedAt = clock.UtcNow
        });

        await db.SaveChangesAsync(ct);
        return new LedgerAccountDto(entity.Id, entity.Code, entity.Name, entity.Type.ToString(), entity.Currency, entity.Active);
    }

    public async Task<PostingRule> CreatePostingRuleAsync(
        CreatePostingRuleRequest req, Guid employeeId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Code) || string.IsNullOrWhiteSpace(req.SourceType))
        {
            throw new EBankException("VALIDATION_ERROR", "code, sourceType, debitAccountId and creditAccountId are required.", 400);
        }

        var debitExists = await db.LedgerAccounts.AnyAsync(a => a.Id == req.DebitAccountId && a.Active, ct);
        var creditExists = await db.LedgerAccounts.AnyAsync(a => a.Id == req.CreditAccountId && a.Active, ct);
        if (!debitExists || !creditExists)
        {
            throw new EBankException("VALIDATION_ERROR", "Both debitAccountId and creditAccountId must reference active ledger accounts.", 400);
        }

        var rule = new PostingRule
        {
            Code = req.Code.Trim(),
            SourceType = req.SourceType.Trim().ToUpperInvariant(),
            DebitAccountId = req.DebitAccountId,
            CreditAccountId = req.CreditAccountId,
            Active = true
        };
        db.PostingRules.Add(rule);
        db.AuditEntries.Add(new AccountingAuditEntry
        {
            EmployeeId = employeeId,
            Action = "POSTING_RULE_CREATED",
            EntityType = nameof(PostingRule),
            EntityId = rule.Id,
            CreatedAt = clock.UtcNow
        });

        await db.SaveChangesAsync(ct);
        return rule;
    }
}

using System.Globalization;
using EBank.Aml.Contracts.Events;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;

namespace EBank.Aml.Application;

/// <summary>
/// Back-office AML alert queue & case investigation service (AML-06..AML-11; spec §11.3.2, §11.8.2–§11.8.4).
/// </summary>
public sealed class AmlCaseService(
    IAmlRepository repository,
    AmlAuditService auditService,
    IFiuClient fiuClient,
    IEventBus eventBus,
    IClock clock)
{
    private const string CaseEntityType = "AmlCase";
    private const int DefaultHistoryDays = 90;
    private const int DefaultFiuTimeoutSec = 10;

    /// <summary>
    /// AML-06 &amp; AML-13: Returns paginated alert queue with filters (status, ruleCode, minScore,
    /// maxScore, from, to, q by customer name/IBAN/alert ID) sorted by riskScore or createdAt.
    /// </summary>
    public async Task<AlertQueuePageDto> GetAlertQueueAsync(
        string? status = null,
        string? ruleCode = null,
        int? minScore = null,
        int? maxScore = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? q = null,
        string? sort = null,
        int page = 0,
        int size = 50,
        CancellationToken ct = default)
    {
        if (page < 0)
            throw AmlErrors.Validation("page must be 0 or greater.");
        if (size < 1 || size > 200)
            throw AmlErrors.Validation("size must be between 1 and 200.");
        if (minScore is < 0 or > 100)
            throw AmlErrors.Validation("minScore must be between 0 and 100.");
        if (maxScore is < 0 or > 100)
            throw AmlErrors.Validation("maxScore must be between 0 and 100.");
        if (minScore.HasValue && maxScore.HasValue && minScore.Value > maxScore.Value)
            throw AmlErrors.Validation("minScore cannot be greater than maxScore.");
        if (from.HasValue && to.HasValue && from.Value > to.Value)
            throw AmlErrors.Validation("from cannot be later than to.");

        var alertStatus = AlertStatus.NEW;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<AlertStatus>(status.Trim(), ignoreCase: true, out alertStatus))
                throw AmlErrors.Validation("status must be NEW, IN_CASE or CLOSED.");
        }

        var (sortField, descending) = ParseSort(sort);

        var filter = new AlertQueueFilter(
            Status: alertStatus,
            RuleCode: string.IsNullOrWhiteSpace(ruleCode) ? null : ruleCode.Trim(),
            MinScore: minScore,
            MaxScore: maxScore,
            From: from,
            To: to,
            Query: string.IsNullOrWhiteSpace(q) ? null : q.Trim(),
            SortField: sortField,
            Descending: descending,
            Page: page,
            Size: size);

        var (alerts, totalItems) = await repository.ListAlertsAsync(filter, ct);

        var txById = await repository.GetTransactionsByIdsAsync(alerts.Select(a => a.ReferenceId), ct);
        var customerById = await repository.GetCustomersByIdsAsync(alerts.Select(a => a.CustomerId), ct);

        var items = alerts.Select(a =>
        {
            txById.TryGetValue(a.ReferenceId, out var tx);
            customerById.TryGetValue(a.CustomerId, out var customer);

            var amount = tx is not null ? FormatMoney(tx.Amount) : "0.00";
            var currency = tx is not null && !string.IsNullOrWhiteSpace(tx.Currency) ? tx.Currency : "EUR";
            var customerName = customer is not null && !string.IsNullOrWhiteSpace(customer.Name)
                ? customer.Name
                : a.CustomerId.ToString();

            return new AlertQueueItemDto(
                Id: a.Id,
                RiskScore: a.RiskScore,
                Status: a.Status.ToString(),
                Reason: a.Reason.ToString(),
                Source: a.Source.ToString(),
                CustomerId: a.CustomerId,
                CustomerName: customerName,
                RuleCodes: a.RuleCodes.ToList(),
                Amount: amount,
                Currency: currency,
                Held: a.Held,
                CreatedAt: a.CreatedAt,
                CaseId: a.CaseId);
        }).ToList();

        return new AlertQueuePageDto(items, page, size, totalItems);
    }

    /// <summary>
    /// AML-07 (F2 steps 1–2, A3): Assigns a NEW alert (and all other NEW alerts of the same customer)
    /// to a newly created IN_REVIEW case owned by the employee.
    /// </summary>
    public async Task<AmlCaseDto> TakeAlertAsync(Guid alertId, Guid employeeId, CancellationToken ct = default)
    {
        if (alertId == Guid.Empty)
            throw AmlErrors.Validation("alertId is required.");
        if (employeeId == Guid.Empty)
            throw AmlErrors.Validation("employeeId is required.");

        var alert = await repository.GetAlertByIdAsync(alertId, ct)
            ?? throw AmlErrors.NotFound($"Alert {alertId} was not found.");

        if (alert.Status != AlertStatus.NEW || alert.CaseId.HasValue)
            throw AmlErrors.AlertAlreadyTaken();

        var now = clock.UtcNow;
        var amlCase = new AmlCase
        {
            Id = Guid.NewGuid(),
            CustomerId = alert.CustomerId,
            AssignedEmployeeId = employeeId,
            Status = CaseStatus.IN_REVIEW,
            Comment = null,
            OpenedAt = now,
            ClosedAt = null,
            Version = 1
        };
        repository.Add(amlCase);

        // F2 step 2: link this alert and all other NEW alerts of the same customer to the case.
        var newAlerts = await repository.ListNewAlertsByCustomerAsync(alert.CustomerId, ct);
        var linkedAlertIds = new List<Guid>(newAlerts.Count);
        foreach (var customerAlert in newAlerts)
        {
            customerAlert.CaseId = amlCase.Id;
            customerAlert.Status = AlertStatus.IN_CASE;
            linkedAlertIds.Add(customerAlert.Id);
        }

        // Ensure the target alert itself is marked IN_CASE even if query ordering differed.
        if (alert.Status != AlertStatus.IN_CASE)
        {
            alert.CaseId = amlCase.Id;
            alert.Status = AlertStatus.IN_CASE;
            linkedAlertIds.Add(alert.Id);
        }

        auditService.Append(
            employeeId,
            "CASE_TAKEN",
            CaseEntityType,
            amlCase.Id,
            oldValue: new { alertId = alert.Id, alertStatus = AlertStatus.NEW.ToString() },
            newValue: new
            {
                status = amlCase.Status.ToString(),
                assignedEmployeeId = employeeId,
                linkedAlertIds
            });

        await repository.SaveChangesAsync(ct);

        return ToCaseDto(amlCase);
    }

    /// <summary>
    /// AML-08 (spec §11.8.2): Loads full case details including matched rules with weights,
    /// first alert transaction, customer replica, earlier cases, 90-day daily outgoing history,
    /// 90-day transaction list, and case audit trail.
    /// </summary>
    public async Task<AmlCaseDetailsDto> GetCaseDetailsAsync(Guid caseId, CancellationToken ct = default)
    {
        var amlCase = await repository.GetCaseByIdAsync(caseId, ct)
            ?? throw AmlErrors.NotFound($"Case {caseId} was not found.");

        var config = await repository.GetConfigAsync(ct);
        var historyDays = ParseIntConfig(config, "historyDays", DefaultHistoryDays);

        var alerts = await repository.ListAlertsByCaseIdAsync(caseId, ct);
        var allRules = await repository.ListAllRulesAsync(ct);
        var rulesByCode = allRules.ToDictionary(r => r.Code, StringComparer.OrdinalIgnoreCase);

        var alertDtos = alerts.Select(a =>
        {
            var matchedRules = a.RuleCodes
                .Select(code => rulesByCode.TryGetValue(code, out var rule)
                    ? new MatchedRuleDto(rule.Code, rule.Name, rule.Weight)
                    : new MatchedRuleDto(code, code, 0))
                .ToList();

            return new CaseAlertDetailDto(
                Id: a.Id,
                RiskScore: a.RiskScore,
                Reason: a.Reason.ToString(),
                Held: a.Held,
                Rules: matchedRules);
        }).ToList();

        CaseTransactionDetailDto? firstTxDto = null;
        var firstAlert = alerts.FirstOrDefault();
        if (firstAlert is not null)
        {
            var firstTx = await repository.GetTransactionAsync(firstAlert.ReferenceId, ct);
            if (firstTx is not null)
            {
                firstTxDto = new CaseTransactionDetailDto(
                    Id: firstTx.Id,
                    Source: firstTx.Source.ToString(),
                    Amount: FormatMoney(firstTx.Amount),
                    Currency: firstTx.Currency,
                    AmountEur: FormatMoney(firstTx.AmountEur),
                    CounterpartyName: firstTx.CounterpartyName,
                    CounterpartyIban: firstTx.CounterpartyIban,
                    CounterpartyCountry: firstTx.CounterpartyCountry,
                    Status: firstTx.Status.ToString(),
                    CreatedAt: firstTx.CreatedAt);
            }
        }

        var customer = await repository.GetCustomerAsync(amlCase.CustomerId, ct);
        var customerDto = customer is not null
            ? new CaseCustomerDetailDto(
                Id: customer.CustomerId,
                Name: customer.Name,
                Type: customer.Type.ToString(),
                KycRiskLevel: customer.KycRiskLevel?.ToString(),
                CustomerSince: customer.CustomerSince)
            : new CaseCustomerDetailDto(
                Id: amlCase.CustomerId,
                Name: string.Empty,
                Type: AmlCustomerType.INDIVIDUAL.ToString(),
                KycRiskLevel: null,
                CustomerSince: null);

        var customerCases = await repository.ListCasesByCustomerAsync(amlCase.CustomerId, ct);
        var earlierCases = customerCases
            .Where(c => c.Id != amlCase.Id)
            .Select(c => new EarlierCaseDto(c.Id, c.Status.ToString(), c.ClosedAt))
            .ToList();

        var todayUtc = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var startDate = todayUtc.AddDays(-(historyDays - 1));
        var fromTimestamp = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        var recentTxs = await repository.ListCustomerTransactionsSinceAsync(amlCase.CustomerId, fromTimestamp, ct);

        // Daily outgoing EUR totals over the last 90 days for W-AML-02 bar chart.
        var dailyOutgoingTotals = recentTxs
            .Where(t => t.Direction == TransactionDirection.OUTGOING && t.Status == AmlTransactionStatus.COMPLETED)
            .GroupBy(t => DateOnly.FromDateTime(t.CreatedAt.UtcDateTime))
            .ToDictionary(g => g.Key, g => g.Sum(t => t.AmountEur));

        var history = new List<DailyOutgoingHistoryDto>(historyDays);
        for (var i = 0; i < historyDays; i++)
        {
            var day = startDate.AddDays(i);
            var total = dailyOutgoingTotals.TryGetValue(day, out var sum) ? sum : 0m;
            history.Add(new DailyOutgoingHistoryDto(day, FormatMoney(total)));
        }

        var transactionSummaries = recentTxs.Select(t => new CustomerTransactionSummaryDto(
            Id: t.Id,
            CreatedAt: t.CreatedAt,
            Direction: t.Direction.ToString(),
            Amount: FormatMoney(t.Amount),
            Currency: t.Currency,
            CounterpartyName: t.CounterpartyName,
            Status: t.Status.ToString())).ToList();

        var auditEntries = await auditService.GetTrailAsync(CaseEntityType, amlCase.Id, ct);
        var auditDtos = auditEntries.Select(e => new CaseAuditEntryDto(
            Time: e.CreatedAt,
            EmployeeId: e.EmployeeId,
            EmployeeName: FormatEmployeeDisplayName(e.EmployeeId),
            Action: e.Action,
            OldValue: e.OldValue,
            NewValue: e.NewValue)).ToList();

        return new AmlCaseDetailsDto(
            Id: amlCase.Id,
            CustomerId: amlCase.CustomerId,
            AssignedEmployeeId: amlCase.AssignedEmployeeId,
            Status: amlCase.Status.ToString(),
            Comment: amlCase.Comment,
            OpenedAt: amlCase.OpenedAt,
            ClosedAt: amlCase.ClosedAt,
            Alerts: alertDtos,
            Transaction: firstTxDto,
            Customer: customerDto,
            EarlierCases: earlierCases,
            History: history,
            Transactions: transactionSummaries,
            Audit: auditDtos);
    }

    /// <summary>
    /// AML-09 (F2 steps 4–6, A4): Closes a case as CLOSED_FALSE_POSITIVE with a mandatory comment,
    /// closes its alerts, records audit entry, and publishes TRANSACTION_RELEASED for every alert with held = true.
    /// </summary>
    public async Task<AmlCaseDto> ReleaseOrCloseFalsePositiveAsync(
        Guid caseId,
        CloseCaseRequest request,
        Guid employeeId,
        CancellationToken ct = default)
    {
        if (employeeId == Guid.Empty)
            throw AmlErrors.Validation("employeeId is required.");

        var amlCase = await repository.GetCaseByIdAsync(caseId, ct)
            ?? throw AmlErrors.NotFound($"Case {caseId} was not found.");

        if (amlCase.Status != CaseStatus.IN_REVIEW)
            throw AmlErrors.CaseClosed();

        if (!string.Equals(request.Status?.Trim(), CaseStatus.CLOSED_FALSE_POSITIVE.ToString(), StringComparison.Ordinal))
            throw AmlErrors.Validation("status must be CLOSED_FALSE_POSITIVE.");

        if (string.IsNullOrWhiteSpace(request.Comment))
            throw AmlErrors.CommentRequired();

        var now = clock.UtcNow;
        var oldStatus = amlCase.Status;
        var oldComment = amlCase.Comment;
        var trimmedComment = request.Comment.Trim();

        amlCase.Status = CaseStatus.CLOSED_FALSE_POSITIVE;
        amlCase.Comment = trimmedComment;
        amlCase.ClosedAt = now;
        amlCase.Version++;

        var alerts = await repository.ListAlertsByCaseIdAsync(caseId, ct);
        var heldAlerts = alerts.Where(a => a.Held).ToList();
        foreach (var alert in alerts)
            alert.Status = AlertStatus.CLOSED;

        if (heldAlerts.Count > 0)
        {
            var heldTxs = await repository.GetTransactionsByIdsAsync(heldAlerts.Select(a => a.ReferenceId), ct);
            foreach (var heldAlert in heldAlerts)
            {
                if (heldTxs.TryGetValue(heldAlert.ReferenceId, out var tx) && tx.Status == AmlTransactionStatus.ON_HOLD)
                    tx.Status = AmlTransactionStatus.PENDING;
            }
        }

        auditService.Append(
            employeeId,
            "CASE_RELEASED",
            CaseEntityType,
            amlCase.Id,
            oldValue: new { status = oldStatus.ToString(), comment = oldComment },
            newValue: new
            {
                status = amlCase.Status.ToString(),
                comment = trimmedComment,
                releasedTransactionIds = heldAlerts.Select(a => a.ReferenceId).ToList()
            });

        await repository.SaveChangesAsync(ct);

        // F2 step 5 & A4: publish TRANSACTION_RELEASED only for held alerts; publish nothing if none are held.
        foreach (var heldAlert in heldAlerts)
        {
            await eventBus.PublishAsync(
                "AML",
                new TransactionReleasedEvent(heldAlert.ReferenceId, amlCase.CustomerId, amlCase.Id),
                ct);
        }

        return ToCaseDto(amlCase);
    }

    /// <summary>
    /// AML-10 & AML-11 (F2 A1, A2, A4): Submits report to FNTT (10s timeout), persists FiuReport,
    /// closes case as CLOSED_REPORTED, records audit entry, and publishes TRANSACTION_REJECTED
    /// without any reason (tipping-off prevention, AML-11) for every alert with held = true.
    /// If FNTT fails or times out, leaves case IN_REVIEW and holds untouched (502 FIU_UNAVAILABLE).
    /// </summary>
    public async Task<FiuReportResponseDto> ReportToFiuAsync(
        Guid caseId,
        ReportToFiuRequest request,
        Guid employeeId,
        CancellationToken ct = default)
    {
        if (employeeId == Guid.Empty)
            throw AmlErrors.Validation("employeeId is required.");

        var amlCase = await repository.GetCaseByIdAsync(caseId, ct)
            ?? throw AmlErrors.NotFound($"Case {caseId} was not found.");

        if (amlCase.Status != CaseStatus.IN_REVIEW)
            throw AmlErrors.CaseClosed();

        if (string.IsNullOrWhiteSpace(request.Comment))
            throw AmlErrors.CommentRequired();

        if (string.IsNullOrWhiteSpace(request.Reason))
            throw AmlErrors.Validation("reason is required when reporting to FNTT.");

        var alerts = await repository.ListAlertsByCaseIdAsync(caseId, ct);
        var heldAlerts = alerts.Where(a => a.Held).ToList();

        var requestedTxIds = request.RelatedTransactionIds is { Count: > 0 }
            ? request.RelatedTransactionIds.Distinct().ToList()
            : alerts.Select(a => a.ReferenceId).Distinct().ToList();

        var relatedTxsById = await repository.GetTransactionsByIdsAsync(
            requestedTxIds.Concat(heldAlerts.Select(a => a.ReferenceId)),
            ct);

        if (request.RelatedTransactionIds is { Count: > 0 })
        {
            foreach (var txId in requestedTxIds)
            {
                if (!relatedTxsById.TryGetValue(txId, out var tx) || tx.CustomerId != amlCase.CustomerId)
                    throw AmlErrors.Validation($"Related transaction {txId} does not belong to customer {amlCase.CustomerId}.");
            }
        }

        var customer = await repository.GetCustomerAsync(amlCase.CustomerId, ct);
        var fiuCustomer = new FiuCustomerPayload(
            Name: customer?.Name ?? string.Empty,
            IdentificationCode: customer?.IdentificationCode ?? string.Empty);

        var fiuTransactions = requestedTxIds
            .Where(relatedTxsById.ContainsKey)
            .Select(id =>
            {
                var tx = relatedTxsById[id];
                return new FiuTransactionPayload(
                    Id: tx.Id,
                    Amount: FormatMoney(tx.Amount),
                    Currency: tx.Currency,
                    Date: tx.CreatedAt,
                    Counterparty: tx.CounterpartyName);
            })
            .ToList();

        var trimmedReason = request.Reason.Trim();
        var trimmedComment = request.Comment.Trim();

        var config = await repository.GetConfigAsync(ct);
        var fiuTimeoutSec = ParseIntConfig(config, "fiuTimeoutSec", DefaultFiuTimeoutSec);

        // Spec §11.8.4 & F2 A2: call FNTT with fiuTimeoutSec (10s). On failure or timeout,
        // return 502 FIU_UNAVAILABLE and keep case IN_REVIEW with holds active.
        FiuSubmissionResult fiuResult;
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(fiuTimeoutSec));
            try
            {
                fiuResult = await fiuClient.SubmitReportAsync(
                    new FiuReportSubmission(amlCase.Id, fiuCustomer, fiuTransactions, trimmedReason),
                    timeoutCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                throw AmlErrors.FiuUnavailable();
            }
        }

        if (fiuResult is null || string.IsNullOrWhiteSpace(fiuResult.Reference))
            throw AmlErrors.FiuUnavailable();

        var now = clock.UtcNow;
        var oldStatus = amlCase.Status;
        var oldComment = amlCase.Comment;

        var fiuReport = new FiuReport
        {
            Id = Guid.NewGuid(),
            CaseId = amlCase.Id,
            Reason = trimmedReason,
            RelatedTransactionIds = requestedTxIds,
            FiuReference = fiuResult.Reference.Trim(),
            ReportedByEmployeeId = employeeId,
            ReportedAt = now
        };
        repository.Add(fiuReport);

        amlCase.Status = CaseStatus.CLOSED_REPORTED;
        amlCase.Comment = trimmedComment;
        amlCase.ClosedAt = now;
        amlCase.Version++;

        foreach (var alert in alerts)
            alert.Status = AlertStatus.CLOSED;

        foreach (var heldAlert in heldAlerts)
        {
            if (relatedTxsById.TryGetValue(heldAlert.ReferenceId, out var tx))
                tx.Status = AmlTransactionStatus.REJECTED;
        }

        auditService.Append(
            employeeId,
            "CASE_REPORTED",
            CaseEntityType,
            amlCase.Id,
            oldValue: new { status = oldStatus.ToString(), comment = oldComment },
            newValue: new
            {
                status = amlCase.Status.ToString(),
                comment = trimmedComment,
                fiuReference = fiuReport.FiuReference,
                relatedTransactionIds = requestedTxIds
            });

        await repository.SaveChangesAsync(ct);

        // AML-10, AML-11, F2 A1 & A4: publish TRANSACTION_REJECTED ONLY for held alerts,
        // with NO reason field so downstream modules cannot leak the FNTT report (tipping-off).
        foreach (var heldAlert in heldAlerts)
        {
            var userId = relatedTxsById.TryGetValue(heldAlert.ReferenceId, out var tx)
                ? tx.InitiatedByUserId ?? Guid.Empty
                : Guid.Empty;

            await eventBus.PublishAsync(
                "AML",
                new TransactionRejectedEvent(heldAlert.ReferenceId, amlCase.CustomerId, userId, amlCase.Id),
                ct);
        }

        return new FiuReportResponseDto(fiuReport.FiuReference, fiuReport.ReportedAt);
    }

    private static (string Field, bool Descending) ParseSort(string? sort)
    {
        if (string.IsNullOrWhiteSpace(sort))
            return ("riskScore", true);

        var trimmed = sort.Trim();
        var descending = trimmed.StartsWith('-');
        var field = descending ? trimmed[1..] : trimmed;

        return field switch
        {
            "riskScore" => ("riskScore", descending),
            "createdAt" => ("createdAt", descending),
            _ => throw AmlErrors.Validation("sort must be riskScore, -riskScore, createdAt or -createdAt.")
        };
    }

    private static int ParseIntConfig(IReadOnlyDictionary<string, string> config, string key, int fallback) =>
        config.TryGetValue(key, out var raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) && val > 0
            ? val
            : fallback;

    private static string FormatMoney(decimal value) =>
        Math.Round(value, 2, MidpointRounding.ToEven).ToString("F2", CultureInfo.InvariantCulture);

    private static string FormatEmployeeDisplayName(Guid employeeId) =>
        DefaultAmlEmployees.GetDisplayName(employeeId);

    private static AmlCaseDto ToCaseDto(AmlCase amlCase) =>
        new(
            amlCase.Id,
            amlCase.CustomerId,
            amlCase.AssignedEmployeeId,
            amlCase.Status.ToString(),
            amlCase.Comment,
            amlCase.OpenedAt,
            amlCase.ClosedAt);
}

using System.Globalization;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Internal;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Time;

namespace EBank.Aml.Application;

/// <summary>
/// Pre-execution transaction screening (AML-01, AML-02, AML-03, AML-05, AML-NFR-06; spec §11.3.1, §11.8.1).
/// </summary>
public sealed class AmlScreeningService(IAmlRepository repository, IClock clock) : IAmlInternalApi
{
    private static readonly HashSet<string> SupportedCurrencies = ["EUR", "USD", "GBP"];

    public async Task<ScreeningResponse> ScreenAsync(ScreeningRequest request, CancellationToken ct = default)
    {
        var (amount, amountEur, currency, country) = ValidateRequest(request);

        // AML-NFR-06: a repeated screening request with the same referenceId returns the first decision
        // and never creates a second alert.
        var existingTx = await repository.GetTransactionAsync(request.ReferenceId, ct);
        if (existingTx is not null)
        {
            var existingAlert = await repository.GetAlertByReferenceIdAsync(request.ReferenceId, ct);
            var existingDecision = existingTx.Status is AmlTransactionStatus.ON_HOLD or AmlTransactionStatus.DECLINED
                ? ScreeningDecision.HOLD
                : ScreeningDecision.ALLOW;
            return new ScreeningResponse(existingDecision, existingAlert?.Id, existingAlert?.RiskScore ?? 0);
        }

        var customer = await repository.GetCustomerAsync(request.CustomerId, ct);
        // Fallback when AmlCustomer or KycRiskLevel is not yet replicated (e.g., before KYC/CRM events arrive):
        // default to LOW (factor 1.0) so normal happy-path transfers are not spuriously blocked.
        var riskLevel = customer?.KycRiskLevel ?? RiskLevel.LOW;
        var isKycRejected = customer?.KycStatus == AmlKycStatus.REJECTED;

        var activeRules = await repository.ListActiveRulesAsync(ct);
        var highRiskCountries = await repository.GetHighRiskCountryCodesAsync(ct);
        var scoringConfig = AmlScoringConfig.FromDictionary(await repository.GetConfigAsync(ct));

        // Load rolling-window completed outgoing history only if any active VELOCITY rule exists.
        IReadOnlyList<AmlTransaction> recentOutgoing = [];
        var maxPeriodHours = activeRules
            .Where(r => r.Type == RuleType.VELOCITY && r.PeriodHours is > 0)
            .Select(r => r.PeriodHours!.Value)
            .DefaultIfEmpty(0)
            .Max();
        if (maxPeriodHours > 0)
        {
            recentOutgoing = await repository.ListCompletedOutgoingSinceAsync(
                request.CustomerId,
                request.CreatedAt.AddHours(-maxPeriodHours),
                request.CreatedAt,
                ct);
        }

        var eval = AmlRuleEvaluator.Evaluate(
            new RuleEvaluationInput(request.ReferenceId, amountEur, country, request.CreatedAt, riskLevel, recentOutgoing),
            activeRules,
            highRiskCountries,
            scoringConfig);

        // AML-03 (F1 A3): HOLD if customer has an open AmlCase or a NEW alert with held = true.
        var openCase = await repository.GetOpenCaseByCustomerAsync(request.CustomerId, ct);
        var hasNewHeldAlert = openCase is null && await repository.HasNewHeldAlertAsync(request.CustomerId, ct);
        var isFlaggedCustomer = openCase is not null || hasNewHeldAlert;

        // AML-02 (F1 A2), AML-03 (F1 A3), F1 A7 (KYC rejected).
        var shouldHold = isKycRejected
                         || isFlaggedCustomer
                         || eval.RiskScore >= scoringConfig.HoldScore
                         || eval.HasHoldAction;

        var txStatus = shouldHold
            ? (request.Source == ScreeningSource.CARD ? AmlTransactionStatus.DECLINED : AmlTransactionStatus.ON_HOLD)
            : AmlTransactionStatus.PENDING;

        var transaction = new AmlTransaction
        {
            Id = request.ReferenceId,
            Source = request.Source,
            CustomerId = request.CustomerId,
            AccountId = request.AccountId,
            InitiatedByUserId = request.InitiatedByUserId,
            Direction = TransactionDirection.OUTGOING,
            Amount = amount,
            Currency = currency,
            AmountEur = amountEur,
            CounterpartyName = request.CounterpartyName?.Trim(),
            CounterpartyIban = request.CounterpartyIban?.Trim(),
            CounterpartyCountry = country,
            Status = txStatus,
            CreatedAt = request.CreatedAt
        };
        repository.Add(transaction);

        // AML-05: create an alert for every transaction that matches at least one rule, or is held by A3/A7.
        AmlAlert? alert = null;
        if (shouldHold || eval.MatchedRules.Count > 0)
        {
            // F1 A6: card transactions are declined immediately and never wait ON_HOLD, so held = false.
            var alertHeld = request.Source != ScreeningSource.CARD && shouldHold;

            alert = new AmlAlert
            {
                Id = Guid.NewGuid(),
                ReferenceId = request.ReferenceId,
                Source = request.Source,
                CustomerId = request.CustomerId,
                CaseId = openCase?.Id,
                RiskScore = eval.RiskScore,
                RuleCodes = eval.MatchedRules.Select(r => r.Code).ToList(),
                Reason = AlertReason.RULE_MATCH,
                Held = alertHeld,
                Status = openCase is not null ? AlertStatus.IN_CASE : AlertStatus.NEW,
                CreatedAt = clock.UtcNow
            };
            repository.Add(alert);
        }

        await repository.SaveChangesAsync(ct);

        var decision = shouldHold ? ScreeningDecision.HOLD : ScreeningDecision.ALLOW;
        return new ScreeningResponse(decision, alert?.Id, eval.RiskScore);
    }

    private static (decimal Amount, decimal AmountEur, string Currency, string Country) ValidateRequest(ScreeningRequest request)
    {
        if (request is null) throw AmlErrors.Validation("Screening request is required.");
        if (request.ReferenceId == Guid.Empty) throw AmlErrors.Validation("referenceId is required.");
        if (request.CustomerId == Guid.Empty) throw AmlErrors.Validation("customerId is required.");
        if (request.InitiatedByUserId == Guid.Empty) throw AmlErrors.Validation("initiatedByUserId is required.");
        if (!string.Equals(request.Direction, "OUTGOING", StringComparison.OrdinalIgnoreCase))
            throw AmlErrors.Validation("Only OUTGOING transactions can be screened.");

        var currency = (request.Currency ?? string.Empty).Trim().ToUpperInvariant();
        if (!SupportedCurrencies.Contains(currency))
            throw AmlErrors.Validation("currency must be EUR, USD, or GBP.");

        var amount = ParsePositiveAmount(request.Amount, "amount");
        var amountEur = ParsePositiveAmount(request.AmountEur, "amountEur");

        var country = (request.CounterpartyCountry ?? string.Empty).Trim().ToUpperInvariant();
        if (country.Length != 2 || !country.All(char.IsLetter))
            throw AmlErrors.Validation("counterpartyCountry must be a 2-letter ISO 3166-1 alpha-2 code.");

        return (amount, amountEur, currency, country);
    }

    private static decimal ParsePositiveAmount(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw)
            || !decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            || value <= 0m
            || decimal.Round(value, 2) != value)
        {
            throw AmlErrors.Validation($"{fieldName} must be a positive decimal with at most 2 decimal places.");
        }

        return value;
    }
}

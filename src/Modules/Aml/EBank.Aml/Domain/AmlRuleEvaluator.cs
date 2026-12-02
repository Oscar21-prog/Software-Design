using System.Globalization;

namespace EBank.Aml.Domain;

public sealed record RuleEvaluationInput(
    Guid TransactionId,
    decimal AmountEur,
    string CounterpartyCountry,
    DateTimeOffset CreatedAt,
    RiskLevel CustomerRiskLevel,
    IReadOnlyList<AmlTransaction> RecentCompletedOutgoing
);

public sealed record RuleEvaluationResult(
    IReadOnlyList<AmlRule> MatchedRules,
    int RiskScore,
    bool HasHoldAction
);

public sealed record AmlScoringConfig(
    int HoldScore,
    int MaxScore,
    decimal LowFactor,
    decimal MediumFactor,
    decimal HighFactor
)
{
    public static AmlScoringConfig Default { get; } = new(70, 100, 1.0m, 1.5m, 2.0m);

    public static AmlScoringConfig FromDictionary(IReadOnlyDictionary<string, string> cfg)
    {
        var defaults = Default;
        var holdScore = cfg.TryGetValue("holdScore", out var hs) && int.TryParse(hs, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedHs)
            ? parsedHs : defaults.HoldScore;
        var maxScore = cfg.TryGetValue("maxScore", out var ms) && int.TryParse(ms, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMs)
            ? parsedMs : defaults.MaxScore;
        var low = cfg.TryGetValue("riskFactor.LOW", out var lf) && decimal.TryParse(lf, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedLow)
            ? parsedLow : defaults.LowFactor;
        var med = cfg.TryGetValue("riskFactor.MEDIUM", out var mf) && decimal.TryParse(mf, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedMed)
            ? parsedMed : defaults.MediumFactor;
        var high = cfg.TryGetValue("riskFactor.HIGH", out var hf) && decimal.TryParse(hf, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedHigh)
            ? parsedHigh : defaults.HighFactor;

        return new AmlScoringConfig(holdScore, maxScore, low, med, high);
    }

    public decimal FactorFor(RiskLevel level) => level switch
    {
        RiskLevel.LOW => LowFactor,
        RiskLevel.MEDIUM => MediumFactor,
        RiskLevel.HIGH => HighFactor,
        _ => LowFactor
    };
}

/// <summary>
/// Pure rule and risk-score evaluation for AML-01 and AML-02 (spec §11.3.1, §11.7.1).
/// </summary>
public static class AmlRuleEvaluator
{
    public static RuleEvaluationResult Evaluate(
        RuleEvaluationInput input,
        IReadOnlyList<AmlRule> activeRules,
        IReadOnlySet<string> highRiskCountries,
        AmlScoringConfig config)
    {
        var matched = new List<AmlRule>();

        foreach (var rule in activeRules)
        {
            if (!rule.Active) continue;

            var isMatch = rule.Type switch
            {
                RuleType.AMOUNT_THRESHOLD => MatchesAmountThreshold(input, rule),
                RuleType.VELOCITY => MatchesVelocity(input, rule),
                RuleType.HIGH_RISK_COUNTRY => MatchesHighRiskCountry(input, highRiskCountries),
                _ => false
            };

            if (isMatch) matched.Add(rule);
        }

        if (matched.Count == 0)
            return new RuleEvaluationResult([], 0, false);

        var weightSum = matched.Sum(r => r.Weight);
        var factor = config.FactorFor(input.CustomerRiskLevel);
        var rawScore = (int)Math.Round(weightSum * factor, MidpointRounding.AwayFromZero);
        var cappedScore = Math.Min(config.MaxScore, Math.Max(0, rawScore));
        var hasHoldAction = matched.Any(r => r.Action == RuleAction.HOLD);

        return new RuleEvaluationResult(matched, cappedScore, hasHoldAction);
    }

    // R1: amountEur > threshold (default 15,000 EUR).
    private static bool MatchesAmountThreshold(RuleEvaluationInput input, AmlRule rule) =>
        rule.Threshold is not null && input.AmountEur > rule.Threshold.Value;

    // R2: current transfer + completed outgoing transfers in the rolling periodHours window before it,
    // each strictly below threshold, total count >= minCount (5), total sum > threshold (15,000 EUR).
    private static bool MatchesVelocity(RuleEvaluationInput input, AmlRule rule)
    {
        if (rule.Threshold is null || rule.PeriodHours is null || rule.MinCount is null)
            return false;

        var threshold = rule.Threshold.Value;
        if (input.AmountEur >= threshold)
            return false;

        var windowStart = input.CreatedAt.AddHours(-rule.PeriodHours.Value);
        var qualifyingHistory = input.RecentCompletedOutgoing
            .Where(t => t.Id != input.TransactionId
                        && t.Direction == TransactionDirection.OUTGOING
                        && t.Status == AmlTransactionStatus.COMPLETED
                        && t.CreatedAt >= windowStart
                        && t.CreatedAt <= input.CreatedAt
                        && t.AmountEur < threshold)
            .ToList();

        var totalCount = qualifyingHistory.Count + 1;
        if (totalCount < rule.MinCount.Value)
            return false;

        var totalAmount = qualifyingHistory.Sum(t => t.AmountEur) + input.AmountEur;
        return totalAmount > threshold;
    }

    // R3: counterpartyCountry in HighRiskCountry (ISO 3166-1 alpha-2).
    private static bool MatchesHighRiskCountry(RuleEvaluationInput input, IReadOnlySet<string> highRiskCountries) =>
        !string.IsNullOrWhiteSpace(input.CounterpartyCountry)
        && highRiskCountries.Contains(input.CounterpartyCountry.Trim().ToUpperInvariant());
}

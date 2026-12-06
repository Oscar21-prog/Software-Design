using EBank.Kyc.Contracts.Enums;

namespace EBank.Kyc.Domain;

public sealed record RiskFactorMatch(string Code, RuleFactor Factor, string Description, int Points);

public sealed record RiskScoreResult(int TotalScore, RiskLevel Level, IReadOnlyList<RiskFactorMatch> Matches);

/// <summary>
/// KYC-04: Pure domain risk scoring engine implementing spec §6.4.2 (RF-01 to RF-08) and K-BR-05.
/// </summary>
public static class RiskScoringEngine
{
    private static readonly HashSet<string> DefaultHighRiskCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        "KP", "IR"
    };

    private static readonly HashSet<string> EuEeaCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        "AT", "BE", "BG", "HR", "CY", "CZ", "DK", "EE", "FI", "FR",
        "DE", "GR", "HU", "IE", "IT", "LV", "LT", "LU", "MT", "NL",
        "PL", "PT", "RO", "SK", "SI", "ES", "SE",
        "IS", "LI", "NO"
    };

    public static RiskScoreResult Calculate(
        KycCase kycCase,
        SubjectSnapshot? snapshot,
        IReadOnlyList<SnapshotParty> parties,
        IReadOnlyList<VerificationCheck> checks,
        ISet<string>? highRiskCountries = null)
    {
        var highRisk = highRiskCountries ?? DefaultHighRiskCountries;
        var matches = new List<RiskFactorMatch>();

        var primaryCountry = kycCase.SubjectType == SubjectType.LEGAL_ENTITY
            ? snapshot?.RegistrationCountry
            : snapshot?.ResidenceCountry;

        // RF-01: Residence or registration country on high-risk list (+60)
        if (!string.IsNullOrWhiteSpace(primaryCountry) && highRisk.Contains(primaryCountry))
        {
            matches.Add(new RiskFactorMatch("RF-01", RuleFactor.COUNTRY, $"High-risk country ({primaryCountry})", 60));
        }

        // RF-02: Nationality of subject, representative or UBO on high-risk list (+60)
        var hasHighRiskNationality =
            (!string.IsNullOrWhiteSpace(snapshot?.Nationality) && highRisk.Contains(snapshot.Nationality)) ||
            parties.Any(p => !string.IsNullOrWhiteSpace(p.Country) && highRisk.Contains(p.Country));
        if (hasHighRiskNationality)
        {
            matches.Add(new RiskFactorMatch("RF-02", RuleFactor.COUNTRY, "Subject or party nationality on high-risk list", 60));
        }

        // RF-03: Residence or registration country outside EU/EEA (+20)
        if (!string.IsNullOrWhiteSpace(primaryCountry) && !EuEeaCountries.Contains(primaryCountry))
        {
            matches.Add(new RiskFactorMatch("RF-03", RuleFactor.COUNTRY, $"Country outside EU/EEA ({primaryCountry})", 20));
        }

        // RF-04: Subject is a LEGAL_ENTITY (+10)
        if (kycCase.SubjectType == SubjectType.LEGAL_ENTITY)
        {
            matches.Add(new RiskFactorMatch("RF-04", RuleFactor.SUBJECT_TYPE, "Subject is a legal entity", 10));
        }

        // RF-05: A UBO or representative lives outside EU/EEA (+20)
        if (parties.Any(p => !string.IsNullOrWhiteSpace(p.Country) && !EuEeaCountries.Contains(p.Country)))
        {
            matches.Add(new RiskFactorMatch("RF-05", RuleFactor.STRUCTURE, "Representative or UBO outside EU/EEA", 20));
        }

        // RF-06: Uncleared PEP hit (+60)
        if (checks.Any(c => c.Type == CheckType.PEP && c.IsUnclearedHit))
        {
            matches.Add(new RiskFactorMatch("RF-06", RuleFactor.PEP, "Confirmed PEP match", 60));
        }

        // RF-07: IDV passed only after a failed attempt (+10)
        if (kycCase.IdvAttempts > 1 && checks.Any(c => c.Type == CheckType.IDENTITY_DOC && c.Result == CheckResult.PASS))
        {
            matches.Add(new RiskFactorMatch("RF-07", RuleFactor.CHECK_RESULT, "IDV passed after a previous failed attempt", 10));
        }

        // RF-08: Registry/UBO discrepancy accepted or failed check (+15)
        if (checks.Any(c => c.Type == CheckType.UBO_MATCH && c.Result == CheckResult.FAIL))
        {
            matches.Add(new RiskFactorMatch("RF-08", RuleFactor.CHECK_RESULT, "Registry data differs from declared UBO structure", 15));
        }

        var total = matches.Sum(m => m.Points);
        var level = total switch
        {
            < 30 => RiskLevel.LOW,
            < 60 => RiskLevel.MEDIUM,
            _ => RiskLevel.HIGH
        };

        return new RiskScoreResult(total, level, matches);
    }

    public static DateOnly ComputeNextReviewDate(DateOnly approvalDate, RiskLevel riskLevel) =>
        riskLevel switch
        {
            RiskLevel.HIGH => approvalDate.AddYears(1),
            RiskLevel.MEDIUM => approvalDate.AddYears(3),
            _ => approvalDate.AddYears(5)
        };
}

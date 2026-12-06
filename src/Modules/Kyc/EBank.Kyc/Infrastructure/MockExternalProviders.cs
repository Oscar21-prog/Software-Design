using EBank.BuildingBlocks.Time;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Providers;

namespace EBank.Kyc.Infrastructure;

/// <summary>
/// KYC-02: Deterministic mock Identity Verification (IDV) provider adapter (Spec §6.10.5, Decision D-006).
/// Triggers: filename containing "fail" -> FAIL, "liveness_fail" -> Liveness FAIL, "expired" -> expired document.
/// Default -> PASS with 5-year validity.
/// </summary>
public sealed class MockIdvProviderAdapter(IClock clock) : IIdvProviderAdapter
{
    public Task<IdvVerificationResponse> VerifyIdentityAsync(
        IdvVerificationRequest request,
        CancellationToken ct = default)
    {
        var name = request.DocumentFileName.ToLowerInvariant();
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

        var docResult = name.Contains("fail") && !name.Contains("liveness_fail")
            ? CheckResult.FAIL
            : CheckResult.PASS;

        var livenessResult = name.Contains("liveness_fail")
            ? CheckResult.FAIL
            : CheckResult.PASS;

        var expiresOn = name.Contains("expired")
            ? today.AddDays(-1)
            : today.AddYears(5);

        if (expiresOn < today)
        {
            docResult = CheckResult.FAIL;
        }

        return Task.FromResult(new IdvVerificationResponse(
            VerificationId: $"idv-{request.ReferenceId:N}",
            DocumentResult: docResult,
            LivenessResult: livenessResult,
            DocumentExpiresOn: expiresOn,
            PersonalCode: null,
            FirstName: null,
            LastName: null
        ));
    }
}

/// <summary>
/// KYC-08: Deterministic mock Company Registry adapter (Spec §6.10.5, Decision D-002).
/// Triggers: registrationNumber containing "INACTIVE" -> IsActive=false;
/// "MISMATCH" -> different legal name and UBO share discrepancy;
/// default -> ACTIVE company matching standard test declarations.
/// </summary>
public sealed class MockCompanyRegistryAdapter(IClock clock) : ICompanyRegistryAdapter
{
    public Task<CompanyRegistryDetails?> LookupCompanyAsync(
        string registrationNumber,
        string countryCode,
        CancellationToken ct = default)
    {
        var reg = registrationNumber.Trim();
        var upper = reg.ToUpperInvariant();
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

        if (upper.Contains("NOTFOUND"))
            return Task.FromResult<CompanyRegistryDetails?>(null);

        var isActive = !upper.Contains("INACTIVE");
        var legalName = upper.Contains("MISMATCH") ? "UAB Different Registry Name" : $"Company {reg}";

        IReadOnlyList<RegistryShareholderRecord> shareholders = upper.Contains("MISMATCH")
            ? [new RegistryShareholderRecord("Undeclared Owner", "38001010000", 50.00m)]
            : [];

        return Task.FromResult<CompanyRegistryDetails?>(new CompanyRegistryDetails(
            RegistrationNumber: reg,
            LegalName: legalName,
            RegistrationCountry: countryCode.Trim().ToUpperInvariant(),
            LegalForm: "UAB",
            RegisteredAddress: "Vilnius, Lithuania",
            RegistrationDate: today.AddYears(-3),
            IsActive: isActive,
            Representatives: [],
            Shareholders: shareholders
        ));
    }
}

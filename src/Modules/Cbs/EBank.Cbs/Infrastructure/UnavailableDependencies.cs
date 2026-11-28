using EBank.Aml.Contracts.Internal;
using EBank.BuildingBlocks.Errors;
using EBank.Crm.Contracts;

namespace EBank.Cbs.Infrastructure;

// TEMPORARY. CRM and AML have published their contracts but not their implementations yet.
// CBS registers these with TryAdd, so the Host can start; as soon as the CRM or AML module registers its
// real implementation, that one is used instead. They answer 503 SERVICE_UNAVAILABLE (§8.10.4), which CBS
// treats as a temporary failure (login fails with the neutral message; AML falls back as BR-14 says).
// Remove this file when both modules are implemented.

internal sealed class UnavailableCrmInternalApi : ICrmInternalApi
{
    public Task<AuthenticateUserResponse> AuthenticateUserAsync(AuthenticateUserRequest request, CancellationToken ct = default) =>
        throw Unavailable();

    public Task<CustomerSummaryResponse?> GetCustomerByIdAsync(Guid customerId, CancellationToken ct = default) =>
        Task.FromResult<CustomerSummaryResponse?>(null);

    public Task<IReadOnlyList<CompanyRepresentativeResponse>> GetCompanyRepresentativesAsync(Guid companyCustomerId, CancellationToken ct = default) =>
        throw Unavailable();

    private static EBankException Unavailable() => new("SERVICE_UNAVAILABLE", "CRM is not available yet.", 503);
}

internal sealed class UnavailableAmlInternalApi : IAmlInternalApi
{
    public Task<ScreeningResponse> ScreenAsync(ScreeningRequest request, CancellationToken ct = default) =>
        throw new EBankException("SERVICE_UNAVAILABLE", "AML is not available yet.", 503);
}

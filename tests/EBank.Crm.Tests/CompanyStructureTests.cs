using EBank.BuildingBlocks.Errors;
using EBank.Crm.Application;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using FluentAssertions;

namespace EBank.Crm.Tests;

public sealed class CompanyStructureTests
{
    private static async Task<(Guid UserId, Guid CustomerId)> RegisterAndActivatePersonAsync(
        CrmTestFixture f,
        string firstName,
        string lastName,
        string email,
        string personalCode)
    {
        var start = await f.Registration.StartRegistrationAsync(
            new StartRegistrationRequest(firstName, lastName, email, "+37060000200", "SecurePass123!", Language.LT));
        var done = await f.Registration.CompleteRegistrationAsync(
            start.RegistrationToken, new CompleteRegistrationRequest(true, true, false, false));

        await f.ProfileService.UpdateProfileAsync(done.UserId, new UpdateProfileRequest(
            null, null, personalCode, new DateOnly(1988, 5, 10), "LT", "LT", null, 1));

        var customer = f.Db.Customers.Single(c => c.Id == done.CustomerId);
        customer.Status = CustomerStatus.ACTIVE;
        customer.KycStatus = KycStatus.APPROVED;
        await f.Db.SaveChangesAsync();

        return (done.UserId, done.CustomerId);
    }

    [Fact]
    public async Task CRM_03_CreateCompany_RequiresApprovedKycAndEnforcesUniqueness()
    {
        using var f = new CrmTestFixture();
        var start = await f.Registration.StartRegistrationAsync(
            new StartRegistrationRequest("Unverified", "User", "unv@example.lt", "+37060000201", "SecurePass123!", Language.EN));
        var unv = await f.Registration.CompleteRegistrationAsync(
            start.RegistrationToken, new CompleteRegistrationRequest(true, true, false, false));

        var req = new CreateCompanyRequest(
            "UAB Baltic Tech",
            "305123456",
            "LT",
            "UAB",
            new ProfileAddressRequest("Laisves pr. 10", "Vilnius", "04215", "LT"),
            RepRole.DIRECTOR);

        // 2A: Unverified caller -> 422 KYC_NOT_APPROVED
        var actUnv = () => f.CompanyService.CreateCompanyAsync(unv.UserId, req);
        (await actUnv.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("KYC_NOT_APPROVED");

        // Verified caller succeeds
        var (directorUserId, _) = await RegisterAndActivatePersonAsync(f, "Jonas", "Direktorius", "dir@example.lt", "38805100001");
        var company = await f.CompanyService.CreateCompanyAsync(directorUserId, req);
        company.RegistrationNumber.Should().Be("305123456");
        company.Representatives.Should().HaveCount(1);

        f.Bus.OfType<CustomerRegisteredEvent>().Should().Contain(e =>
            e.CustomerId == company.CustomerId && e.Type == CustomerType.LEGAL_ENTITY && e.RegistrationNumber == "305123456");

        // 2B: Duplicate company -> 409 COMPANY_ALREADY_REGISTERED
        var actDup = () => f.CompanyService.CreateCompanyAsync(directorUserId, req);
        var dupEx = (await actDup.Should().ThrowAsync<EBankException>()).Which;
        dupEx.Code.Should().Be("COMPANY_ALREADY_REGISTERED");
        dupEx.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task C_BR_09_And_C_BR_10_RepresentativesLastDirectorAndBeneficialOwnerShares()
    {
        using var f = new CrmTestFixture();
        var (dirUserId, _) = await RegisterAndActivatePersonAsync(f, "Jonas", "Boss", "boss@example.lt", "38805100010");
        var (_, accCustomerId) = await RegisterAndActivatePersonAsync(f, "Rasa", "Buhaltere", "rasa@example.lt", "49203150020");

        var company = await f.CompanyService.CreateCompanyAsync(dirUserId, new CreateCompanyRequest(
            "UAB Nord Finance", "306999888", "LT", "UAB",
            new ProfileAddressRequest("Gedimino 9", "Vilnius", "01103", "LT"),
            RepRole.DIRECTOR));

        var directorRep = company.Representatives.Single();

        // 2D: Cannot end last director
        var actLastDir = () => f.CompanyService.EndRepresentativeRoleAsync(
            dirUserId, company.CustomerId, directorRep.Id, new DateOnly(2026, 12, 6));
        (await actLastDir.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("LAST_DIRECTOR");

        // Add accountant by personal code
        var addedRep = await f.CompanyService.AddRepresentativeAsync(dirUserId, company.CustomerId,
            new AddRepresentativeRequest("49203150020", RepRole.ACCOUNTANT, new DateOnly(2026, 12, 1)));
        addedRep.PersonCustomerId.Should().Be(accCustomerId);

        // Internal API returns both representatives for CBS mandates
        var internalReps = await f.InternalApi.GetCompanyRepresentativesAsync(company.CustomerId);
        internalReps.Should().HaveCount(2);

        // C-BR-10: Share <= 25.00 rejected
        var lowShare = () => f.CompanyService.AddBeneficialOwnerAsync(dirUserId, company.CustomerId,
            new AddBeneficialOwnerRequest("Minor Owner", null, "LT", 25.00m, new DateOnly(2026, 1, 1)));
        (await lowShare.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("INVALID_SHARE");

        // Add 60% owner -> OK
        await f.CompanyService.AddBeneficialOwnerAsync(dirUserId, company.CustomerId,
            new AddBeneficialOwnerRequest("Jonas Boss", "38805100010", "LT", 60.00m, new DateOnly(2026, 1, 1)));

        // Adding 45% owner (total 105%) -> rejected
        var over100 = () => f.CompanyService.AddBeneficialOwnerAsync(dirUserId, company.CustomerId,
            new AddBeneficialOwnerRequest("Other Owner", null, "LT", 45.00m, new DateOnly(2026, 1, 1)));
        (await over100.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("INVALID_SHARE");
    }
}

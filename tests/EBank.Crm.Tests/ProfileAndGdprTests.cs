using EBank.BuildingBlocks.Errors;
using EBank.Crm.Application;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using FluentAssertions;

namespace EBank.Crm.Tests;

public sealed class ProfileAndGdprTests
{
    private static async Task<(CrmTestFixture Fixture, Guid UserId, Guid CustomerId)> RegisterUserAsync(
        string email = "ona@example.lt",
        string password = "SecurePassword123!")
    {
        var f = new CrmTestFixture();
        var start = await f.Registration.StartRegistrationAsync(
            new StartRegistrationRequest("Ona", "Onaite", email, "+37060000100", password, Language.LT));
        var done = await f.Registration.CompleteRegistrationAsync(
            start.RegistrationToken,
            new CompleteRegistrationRequest(true, true, false, true));
        return (f, done.UserId, done.CustomerId);
    }

    [Fact]
    public async Task C_BR_07_ActiveCustomer_SensitiveChange_PublishesSensitiveDataChangedAndBlocksPersonalCodeEdit()
    {
        var (f, userId, customerId) = await RegisterUserAsync();
        using var _ = f;

        // While PROSPECT, customer can set personal code and DOB
        var updated = await f.ProfileService.UpdateProfileAsync(userId, new UpdateProfileRequest(
            FirstName: null,
            LastName: null,
            PersonalCode: "49001010001",
            DateOfBirth: new DateOnly(1990, 1, 1),
            Nationality: "LT",
            ResidenceCountry: "LT",
            Address: new ProfileAddressRequest("Gedimino pr. 1", "Vilnius", "01103", "LT"),
            Version: 1));
        updated.PersonalCode.Should().Be("49001010001");
        f.Bus.OfType<SensitiveDataChangedEvent>().Should().BeEmpty(); // still PROSPECT

        // Activate customer
        await f.StatusService.ApplyStatusActionAsync(
            customerId,
            new CustomerStatusActionRequest("ACTIVATE", StatusReason.KYC_APPROVED, "Approved", updated.Version));

        // Now ACTIVE: customer cannot change personalCode
        var forbidden = () => f.ProfileService.UpdateProfileAsync(userId, new UpdateProfileRequest(
            null, null, "49001019999", null, null, null, null, 3));
        var ex = (await forbidden.Should().ThrowAsync<EBankException>()).Which;
        ex.Code.Should().Be("PERMISSION_DENIED");
        ex.StatusCode.Should().Be(403);

        // Changing name/address while ACTIVE publishes SENSITIVE_DATA_CHANGED
        await f.ProfileService.UpdateProfileAsync(userId, new UpdateProfileRequest(
            "Ona", "Kazlauskiene", null, null, null, null,
            new ProfileAddressRequest("Konstitucijos pr. 20", "Vilnius", "09308", "LT"),
            3));

        var sensitive = f.Bus.OfType<SensitiveDataChangedEvent>().Single();
        sensitive.CustomerId.Should().Be(customerId);
        sensitive.FieldGroups.Should().Contain(SensitiveFieldGroup.NAME);
        sensitive.FieldGroups.Should().Contain(SensitiveFieldGroup.ADDRESS);
    }

    [Fact]
    public async Task C_BR_08_UpdateContacts_RequiresCurrentPassword()
    {
        var (f, userId, _) = await RegisterUserAsync();
        using var _ = f;

        var bad = () => f.ProfileService.UpdateContactsAsync(
            userId, new UpdateContactsRequest("new@example.lt", "+37069999999", "WrongPass1!"));
        var ex = (await bad.Should().ThrowAsync<EBankException>()).Which;
        ex.Code.Should().Be("INVALID_CREDENTIALS");
        ex.StatusCode.Should().Be(401);

        var (email, phone) = await f.ProfileService.UpdateContactsAsync(
            userId, new UpdateContactsRequest("new@example.lt", "+37069999999", "SecurePassword123!"));
        email.Should().Be("new@example.lt");
        phone.Should().Be("+37069999999");
        f.Bus.OfType<CustomerProfileUpdatedEvent>().Should().NotBeEmpty();
    }

    [Fact]
    public async Task C_BR_11_ConsentChange_BlocksDataProcessingWithdrawalAndPublishesEvent()
    {
        var (f, userId, _) = await RegisterUserAsync();
        using var _ = f;

        var act = () => f.GdprService.UpdateConsentAsync(userId, ConsentPurpose.DATA_PROCESSING, false);
        var ex = (await act.Should().ThrowAsync<EBankException>()).Which;
        ex.Code.Should().Be("CONSENT_REQUIRED");
        ex.StatusCode.Should().Be(422);

        var consent = await f.GdprService.UpdateConsentAsync(userId, ConsentPurpose.MARKETING, true);
        consent.Granted.Should().BeTrue();
        var ev = f.Bus.OfType<ConsentChangedEvent>().Single();
        ev.Purpose.Should().Be(ConsentPurpose.MARKETING);
        ev.Granted.Should().BeTrue();
    }

    [Fact]
    public async Task C_BR_13_And_C_BR_14_DataExportAndErasureRetention()
    {
        var (f, userId, customerId) = await RegisterUserAsync();
        using var _ = f;

        // Export succeeds and produces ZIP bytes
        var exportReq = await f.GdprService.CreateDataRequestAsync(userId, DataRequestType.EXPORT);
        exportReq.Status.Should().Be(DataRequestStatus.COMPLETED);
        var (zipBytes, fileName) = await f.GdprService.DownloadExportFileAsync(userId, exportReq.Id);
        zipBytes.Length.Should().BeGreaterThan(0);
        fileName.Should().EndWith(".zip");

        // Erasure while active is refused with RETENTION_OBLIGATION
        var refused = await f.GdprService.CreateDataRequestAsync(userId, DataRequestType.ERASURE);
        refused.Status.Should().Be(DataRequestStatus.REFUSED);
        refused.Reason.Should().Be("RETENTION_OBLIGATION");

        // Close customer and advance 8+ years -> erasure completes and anonymizes
        await f.StatusService.ApplyStatusActionAsync(
            customerId, new CustomerStatusActionRequest("CLOSE", StatusReason.CUSTOMER_REQUEST, "Closing", 1));
        f.Clock.Advance(TimeSpan.FromDays(365 * 8 + 10));

        var erased = await f.GdprService.CreateDataRequestAsync(userId, DataRequestType.ERASURE);
        erased.Status.Should().Be(DataRequestStatus.COMPLETED);
        f.Db.Customers.Single(c => c.Id == customerId).DisplayName.Should().Be("ANONYMIZED");
    }
}

using EBank.BuildingBlocks.Errors;
using EBank.Crm.Application;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Events;
using FluentAssertions;

namespace EBank.Crm.Tests;

public sealed class CustomerStatusTests
{
    private static async Task<CrmTestFixture> CreateRegisteredFixtureAsync()
    {
        var f = new CrmTestFixture();
        var startRes = await f.Registration.StartRegistrationAsync(
            new StartRegistrationRequest("Vytautas", "Didysis", "vytautas@valdovai.lt", "+37060000002", "GrandDuke2026!", Language.LT));
        await f.Registration.CompleteRegistrationAsync(startRes.RegistrationToken,
            new CompleteRegistrationRequest(true, true, true, true));
        return f;
    }

    [Fact]
    public async Task CRM_04_Activation_PublishesCustomerActivatedEvent()
    {
        using var f = await CreateRegisteredFixtureAsync();
        var customer = f.Db.Customers.Single();

        var updated = await f.StatusService.ApplyStatusActionAsync(
            customer.Id,
            new CustomerStatusActionRequest("ACTIVATE", StatusReason.KYC_APPROVED, "Manual test activation", customer.Version));

        updated.Status.Should().Be(CustomerStatus.ACTIVE);
        updated.Version.Should().Be(2);

        var activatedEvent = f.Bus.OfType<CustomerActivatedEvent>().Single();
        activatedEvent.CustomerId.Should().Be(customer.Id);
        activatedEvent.UserId.Should().Be(customer.UserId);
    }

    [Fact]
    public async Task CRM_04_BlockAndUnblock_TogglesUserAndCustomerStatuses()
    {
        using var f = await CreateRegisteredFixtureAsync();
        var customer = f.Db.Customers.Single();

        // First activate
        await f.StatusService.ApplyStatusActionAsync(customer.Id, new CustomerStatusActionRequest("ACTIVATE", StatusReason.KYC_APPROVED, null, 1));

        // Block customer
        await f.StatusService.ApplyStatusActionAsync(customer.Id, new CustomerStatusActionRequest("BLOCK", StatusReason.SUSPECTED_FRAUD, "Suspicious pattern", 2));

        var blockedCustomer = f.Db.Customers.Single();
        blockedCustomer.Status.Should().Be(CustomerStatus.BLOCKED);
        blockedCustomer.StatusBeforeBlock.Should().Be(CustomerStatus.ACTIVE);

        var user = f.Db.Users.Single();
        user.Status.Should().Be(UserStatus.BLOCKED);

        // Unblock customer
        await f.StatusService.ApplyStatusActionAsync(customer.Id, new CustomerStatusActionRequest("UNBLOCK", StatusReason.OTHER, "Cleared", 3));

        var unblockedCustomer = f.Db.Customers.Single();
        unblockedCustomer.Status.Should().Be(CustomerStatus.ACTIVE);
        unblockedCustomer.StatusBeforeBlock.Should().BeNull();

        var unblockedUser = f.Db.Users.Single();
        unblockedUser.Status.Should().Be(UserStatus.ACTIVE);
    }

    [Fact]
    public async Task CRM_04_VersionMismatch_ThrowsVersionConflict()
    {
        using var f = await CreateRegisteredFixtureAsync();
        var customer = f.Db.Customers.Single();

        var act = () => f.StatusService.ApplyStatusActionAsync(
            customer.Id,
            new CustomerStatusActionRequest("ACTIVATE", StatusReason.KYC_APPROVED, null, 999));

        var ex = (await act.Should().ThrowAsync<EBankException>()).Which;
        ex.Code.Should().Be("VERSION_CONFLICT");
        ex.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task CRM_04_KycApprovedHandler_TransitionsOnboardingToActiveAndPublishesCustomerActivated()
    {
        using var f = await CreateRegisteredFixtureAsync();
        var customer = f.Db.Customers.Single();
        customer.Status = CustomerStatus.ONBOARDING;
        await f.Db.SaveChangesAsync();

        var handler = new KycApprovedHandler(f.Db, f.Clock, f.Bus);
        await handler.HandleAsync(
            Guid.NewGuid(),
            new KycApprovedEvent(Guid.NewGuid(), customer.Id, customer.UserId, EBank.Kyc.Contracts.Enums.CaseType.ONBOARDING, EBank.Kyc.Contracts.Enums.RiskLevel.LOW, DateOnly.FromDateTime(DateTime.UtcNow.AddYears(1))));

        var updatedCustomer = f.Db.Customers.Single();
        updatedCustomer.Status.Should().Be(CustomerStatus.ACTIVE);
        updatedCustomer.KycStatus.Should().Be(KycStatus.APPROVED);

        var activatedEvent = f.Bus.OfType<CustomerActivatedEvent>().Single();
        activatedEvent.CustomerId.Should().Be(customer.Id);
    }
}


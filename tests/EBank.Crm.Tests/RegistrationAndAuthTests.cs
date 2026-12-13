using System.Text.Json;
using EBank.BuildingBlocks.Errors;
using EBank.Crm.Application;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Infrastructure;
using FluentAssertions;

namespace EBank.Crm.Tests;

public sealed class RegistrationAndAuthTests
{
    [Theory]
    [InlineData("EN", Language.EN)]
    [InlineData("LT", Language.LT)]
    public void CRM_01_RegistrationRequest_DeserializesLanguageString(string language, Language expected)
    {
        var json = JsonSerializer.Serialize(new
        {
            firstName = "Jonas",
            lastName = "Jonaitis",
            email = "jonas@example.lt",
            phone = "+37060000001",
            password = "SecurePassword123!",
            language
        });

        var request = JsonSerializer.Deserialize<StartRegistrationRequest>(
            json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        request.Should().NotBeNull();
        request!.Language.Should().Be(expected);
    }

    [Theory]
    [InlineData("short1!")]
    [InlineData("nouppercase1!")]
    [InlineData("NOLOWERCASE1!")]
    [InlineData("NoDigitHere!")]
    [InlineData("NoSpecialChar1")]
    public void C_BR_02_PasswordPolicy_RejectsWeakPasswords(string weakPassword)
    {
        var fixture = new CrmTestFixture();
        var act = () => fixture.PasswordService.ValidatePolicy(weakPassword);
        act.Should().Throw<EBankException>()
            .Which.Code.Should().Be("WEAK_PASSWORD");
    }

    [Fact]
    public async Task CRM_01_RegistrationFlow_CreatesUserAndCustomerAndPublishesEvent()
    {
        using var f = new CrmTestFixture();

        // Step 1: Start Registration
        var startReq = new StartRegistrationRequest(
            FirstName: "Jonas",
            LastName: "Jonaitis",
            Email: "jonas@example.lt",
            Phone: "+37060000001",
            Password: "SecurePassword123!",
            Language: Language.LT
        );

        var startRes = await f.Registration.StartRegistrationAsync(startReq);
        startRes.RegistrationToken.Should().NotBeNullOrWhiteSpace();
        startRes.ExpiresAt.Should().BeAfter(f.Clock.UtcNow);

        // Step 2: Complete Registration
        var completeReq = new CompleteRegistrationRequest(
            TermsAccepted: true,
            DataProcessing: true,
            Marketing: false,
            EStatements: true
        );

        var completeRes = await f.Registration.CompleteRegistrationAsync(startRes.RegistrationToken, completeReq);
        completeRes.UserId.Should().NotBeEmpty();
        completeRes.CustomerId.Should().NotBeEmpty();

        // Verify Event
        var registeredEvent = f.Bus.OfType<CustomerRegisteredEvent>().Single();
        registeredEvent.CustomerId.Should().Be(completeRes.CustomerId);
        registeredEvent.UserId.Should().Be(completeRes.UserId);
        registeredEvent.Email.Should().Be("jonas@example.lt");
        registeredEvent.Language.Should().Be(Language.LT);

        // Verify Authentication Works with ICrmInternalApi
        var authRes = await f.InternalApi.AuthenticateUserAsync(new AuthenticateUserRequest("jonas@example.lt", "SecurePassword123!"));
        authRes.UserId.Should().Be(completeRes.UserId);
        authRes.CustomerId.Should().Be(completeRes.CustomerId);
        authRes.UserStatus.Should().Be(UserStatus.ACTIVE);
        authRes.CustomerStatus.Should().Be(CustomerStatus.PROSPECT);
    }

    [Fact]
    public async Task C_BR_01_DuplicateEmail_IsRejected()
    {
        using var f = new CrmTestFixture();
        var req = new StartRegistrationRequest("A", "B", "dup@test.lt", "+37061111111", "Password123!", Language.EN);
        await f.Registration.StartRegistrationAsync(req);

        var act = () => f.Registration.StartRegistrationAsync(req);
        var ex = (await act.Should().ThrowAsync<EBankException>()).Which;
        ex.Code.Should().Be("EMAIL_ALREADY_USED");
        ex.StatusCode.Should().Be(409);
    }

    [Fact]
    public async Task C_BR_03_FailedLogins_LocksUserAfterFiveAttempts()
    {
        using var f = new CrmTestFixture();
        var startReq = new StartRegistrationRequest("Petras", "Petraitis", "petras@test.lt", "+37062222222", "SecurePass1!", Language.EN);
        var startRes = await f.Registration.StartRegistrationAsync(startReq);
        await f.Registration.CompleteRegistrationAsync(startRes.RegistrationToken, new CompleteRegistrationRequest(true, true, false, false));

        // 4 failed attempts
        for (var i = 0; i < 4; i++)
        {
            var act = () => f.InternalApi.AuthenticateUserAsync(new AuthenticateUserRequest("petras@test.lt", "WrongPassword1!"));
            var ex = (await act.Should().ThrowAsync<EBankException>()).Which;
            ex.Code.Should().Be("INVALID_CREDENTIALS");
            ex.StatusCode.Should().Be(401);
        }

        // 5th failed attempt locks user
        var fifthAct = () => f.InternalApi.AuthenticateUserAsync(new AuthenticateUserRequest("petras@test.lt", "WrongPassword1!"));
        var fifthEx = (await fifthAct.Should().ThrowAsync<EBankException>()).Which;
        fifthEx.Code.Should().Be("INVALID_CREDENTIALS");

        // 6th attempt even with correct password is locked
        var lockedAct = () => f.InternalApi.AuthenticateUserAsync(new AuthenticateUserRequest("petras@test.lt", "SecurePass1!"));
        var lockedEx = (await lockedAct.Should().ThrowAsync<EBankException>()).Which;
        lockedEx.Code.Should().Be("USER_LOCKED");
        lockedEx.StatusCode.Should().Be(403);

        // After 15 minutes, user can log in with correct password
        f.Clock.Advance(TimeSpan.FromMinutes(16));
        var successRes = await f.InternalApi.AuthenticateUserAsync(new AuthenticateUserRequest("petras@test.lt", "SecurePass1!"));
        successRes.UserStatus.Should().Be(UserStatus.ACTIVE);
    }

    [Fact]
    public async Task D_021_DefaultEmployees_SeedAndAuthenticateWithoutCustomerRecord()
    {
        using var f = new CrmTestFixture();

        await CrmEmployeeSeeder.SeedAsync(f.Db, f.PasswordService, f.Clock, f.Bus);

        // All 5 employees publish contact details (email + phone) so Notification can send login OTPs
        f.Bus.OfType<CustomerProfileUpdatedEvent>().Should().HaveCount(5);

        foreach (var emp in DefaultCrmEmployees.All)
        {
            var res = await f.InternalApi.AuthenticateUserAsync(
                new AuthenticateUserRequest(emp.Email, DefaultCrmEmployees.DefaultPassword));
            res.UserId.Should().Be(emp.UserId);
            res.UserStatus.Should().Be(UserStatus.ACTIVE);
            res.CustomerId.Should().Be(Guid.Empty);
        }

        // Wrong password for employee is still rejected with 401 INVALID_CREDENTIALS
        var wrongAct = () => f.InternalApi.AuthenticateUserAsync(
            new AuthenticateUserRequest("compliance@ebank.lt", "WrongPassword1!"));
        (await wrongAct.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("INVALID_CREDENTIALS");
    }
}


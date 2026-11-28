using EBank.BuildingBlocks.Errors;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using FluentAssertions;

namespace EBank.Cbs.Tests;

public sealed class AuthAndScaTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();

    private static TestFixture WithValidUser(UserStatus userStatus = UserStatus.ACTIVE, CustomerStatus customerStatus = CustomerStatus.ACTIVE)
    {
        var f = new TestFixture();
        f.Crm.Authenticate = r => r.Password == "correct"
            ? new AuthenticateUserResponse(UserId, userStatus, CustomerId, customerStatus)
            : throw new EBankException("INVALID_CREDENTIALS", "wrong", 401);
        return f;
    }

    private static string WrongCode(string code) => ((int.Parse(code) + 1) % 1_000_000).ToString("D6");

    [Fact]
    public async Task F6_Login_PublishesOtpRequestedWithSixDigitCode()
    {
        var f = WithValidUser();
        var challengeId = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");

        challengeId.Should().NotBeEmpty();
        var otp = f.Bus.OfType<OtpRequestedEvent>().Single();
        otp.UserId.Should().Be(UserId);
        otp.Purpose.Should().Be(OtpPurpose.LOGIN);
        otp.Code.Should().MatchRegex("^[0-9]{6}$");
    }

    [Theory]
    [InlineData("wrong", UserStatus.ACTIVE, CustomerStatus.ACTIVE)]
    [InlineData("correct", UserStatus.BLOCKED, CustomerStatus.ACTIVE)]
    [InlineData("correct", UserStatus.ACTIVE, CustomerStatus.BLOCKED)]
    [InlineData("correct", UserStatus.ACTIVE, CustomerStatus.CLOSED)]
    public async Task F6_6C_EveryLoginFailure_GivesTheSameNeutralMessage(string password, UserStatus user, CustomerStatus customer)
    {
        var f = WithValidUser(user, customer);
        var act = () => f.Auth.LoginAsync("a@b.lt", password, "Pixel 8");

        var ex = (await act.Should().ThrowAsync<EBankException>()).Which;
        ex.Code.Should().Be("INVALID_CREDENTIALS");
        ex.Message.Should().Be("Sign-in failed.");
        f.Bus.Published.Should().BeEmpty();
    }

    [Fact]
    public async Task F6_OnboardingCustomer_CanLogIn()
    {
        var f = WithValidUser(customerStatus: CustomerStatus.ONBOARDING);
        var challengeId = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        challengeId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task CBS06_VerifyLogin_ReturnsTokensAndPublishesNewDeviceOnlyOnce()
    {
        var f = WithValidUser();

        var first = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        var tokens = await f.Auth.VerifyLoginAsync(first, f.LastCode(UserId));
        tokens.AccessToken.Should().NotBeNullOrEmpty();
        tokens.RefreshToken.Should().NotBeNullOrEmpty();
        tokens.ExpiresIn.Should().Be(300);

        var second = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        await f.Auth.VerifyLoginAsync(second, f.LastCode(UserId));

        f.Bus.OfType<NewDeviceLoginEvent>().Should().ContainSingle()
            .Which.DeviceName.Should().Be("Pixel 8");
    }

    [Fact]
    public async Task BR04_ThreeWrongCodes_FailTheChallenge()
    {
        var f = WithValidUser();
        var id = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        var code = f.LastCode(UserId);

        for (var i = 0; i < 3; i++)
            await f.Invoking(x => x.Auth.VerifyLoginAsync(id, WrongCode(code)))
                .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");

        // Even the right code no longer works: the user starts again (6A).
        await f.Invoking(x => x.Auth.VerifyLoginAsync(id, code))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");
        (await f.Repository.GetChallengeAsync(id))!.Status.Should().Be(OtpChallengeStatus.FAILED);
    }

    [Fact]
    public async Task BR04_Code_ExpiresAfterFiveMinutes()
    {
        var f = WithValidUser();
        var id = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        f.Clock.Advance(TimeSpan.FromMinutes(5));

        await f.Invoking(x => x.Auth.VerifyLoginAsync(id, f.LastCode(UserId)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");
        (await f.Repository.GetChallengeAsync(id))!.Status.Should().Be(OtpChallengeStatus.EXPIRED);
    }

    [Fact]
    public async Task F6_6B_AtMostThreeCodesPerFifteenMinutes()
    {
        var f = WithValidUser();
        for (var i = 0; i < 3; i++) await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");

        await f.Invoking(x => x.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");

        f.Clock.Advance(TimeSpan.FromMinutes(15));
        await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
    }

    [Fact]
    public async Task BR15_Refresh_RejectedAfterFifteenMinutesOfInactivity()
    {
        var f = WithValidUser();
        var id = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        var tokens = await f.Auth.VerifyLoginAsync(id, f.LastCode(UserId));

        f.Clock.Advance(TimeSpan.FromMinutes(14));
        await f.Auth.RefreshAsync(tokens.RefreshToken);

        f.Clock.Advance(TimeSpan.FromMinutes(2)); // 16 minutes since the last activity
        await f.Invoking(x => x.Auth.RefreshAsync(tokens.RefreshToken))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SESSION_EXPIRED");
    }

    [Fact]
    public async Task BR15_Activity_KeepsTheSessionAlive()
    {
        var f = WithValidUser();
        var id = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        var tokens = await f.Auth.VerifyLoginAsync(id, f.LastCode(UserId));
        var session = f.Db.Sessions.Single();

        f.Clock.Advance(TimeSpan.FromMinutes(10));
        await f.Auth.TouchSessionAsync(session.Id);
        f.Clock.Advance(TimeSpan.FromMinutes(10));

        var refreshed = await f.Auth.RefreshAsync(tokens.RefreshToken);
        refreshed.AccessToken.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task BR15_Logout_EndsTheSessionAtOnce()
    {
        var f = WithValidUser();
        var id = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");
        var tokens = await f.Auth.VerifyLoginAsync(id, f.LastCode(UserId));

        await f.Auth.LogoutAsync(tokens.RefreshToken);

        await f.Invoking(x => x.Auth.RefreshAsync(tokens.RefreshToken))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SESSION_EXPIRED");
    }

    [Fact]
    public async Task F6_ScaToken_IsSingleUseAndBoundToPurposeAndReference()
    {
        var f = new TestFixture();
        var cardId = Guid.NewGuid();
        var token = await f.ScaTokenAsync(UserId, OtpPurpose.CARD_ACTIVATION, cardId);

        await f.Invoking(x => x.Internal.ValidateScaTokenAsync(new ValidateScaTokenRequest(token, OtpPurpose.CARD_REPAYMENT, cardId)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");

        (await f.Internal.ValidateScaTokenAsync(new ValidateScaTokenRequest(token, OtpPurpose.CARD_ACTIVATION, cardId)))
            .Valid.Should().BeTrue();

        await f.Invoking(x => x.Internal.ValidateScaTokenAsync(new ValidateScaTokenRequest(token, OtpPurpose.CARD_ACTIVATION, cardId)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");
    }

    [Fact]
    public async Task F6_ScaToken_ExpiresAfterFiveMinutes()
    {
        var f = new TestFixture();
        var cardId = Guid.NewGuid();
        var token = await f.ScaTokenAsync(UserId, OtpPurpose.CARD_ACTIVATION, cardId);
        f.Clock.Advance(TimeSpan.FromMinutes(5));

        await f.Invoking(x => x.Internal.ValidateScaTokenAsync(new ValidateScaTokenRequest(token, OtpPurpose.CARD_ACTIVATION, cardId)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");
    }

    [Fact]
    public async Task F6_LoginChallenge_CannotBeUsedForAnOperationToken()
    {
        var f = WithValidUser();
        var id = await f.Auth.LoginAsync("a@b.lt", "correct", "Pixel 8");

        await f.Invoking(x => x.Sca.VerifyOperationChallengeAsync(UserId, id, f.LastCode(UserId)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");
    }
}

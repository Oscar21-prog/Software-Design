using EBank.BuildingBlocks.Errors;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;
using FluentAssertions;

namespace EBank.Cbs.Tests;

/// <summary>CBS-02 (mandates, dual-signature setting, F1 steps 3-4) and PAY-04 (dual-signature payments, F3).</summary>
public sealed class MandateAndDualSignatureTests
{
    private const string GermanIban = "DE89370400440532013000";

    private sealed record Company(
        TestFixture F, CustomerReplica Entity, CustomerReplica Admin, CustomerReplica Accountant,
        CustomerReplica Director, Account Account);

    private static readonly MandatePermission[] All =
        [MandatePermission.VIEW, MandatePermission.CREATE_PAYMENTS, MandatePermission.APPROVE_PAYMENTS];

    /// <summary>A company whose registered user (Admin) opened an account and funded it with EUR 5,000.</summary>
    private static async Task<Company> CompanyAsync()
    {
        var f = new TestFixture();
        var admin = await f.AddCustomerAsync();
        var entity = await f.AddCustomerAsync(legalEntity: true, userId: admin.UserId);
        var accountant = await f.AddCustomerAsync();
        var director = await f.AddCustomerAsync();
        var view = await f.Accounts.OpenAsync(admin.UserId, admin.CustomerId, AccountType.CURRENT, "EUR", entity.CustomerId);
        var account = f.Db.Accounts.Single(a => a.Id == view.Account.Id);
        account.Balance = 5_000m;
        await f.Db.SaveChangesAsync();
        return new Company(f, entity, admin, accountant, director, account);
    }

    private static async Task<IReadOnlyList<AccountMandate>> ReplaceAsync(Company c, bool dual, params MandateItem[] items)
    {
        var token = await c.F.ScaTokenAsync(c.Admin.UserId, OtpPurpose.MANDATE_CHANGE, c.Account.Id);
        return await c.F.Mandates.ReplaceAsync(c.Admin.UserId, c.Admin.CustomerId, c.Account.Id, dual, items, token);
    }

    private static MandateItem AdminItem(Company c) => new(c.Admin.UserId, MandateRole.ADMIN, All);
    private static MandateItem AccountantItem(Company c) =>
        new(c.Accountant.UserId, MandateRole.ACCOUNTANT, [MandatePermission.VIEW, MandatePermission.CREATE_PAYMENTS]);
    private static MandateItem DirectorItem(Company c) =>
        new(c.Director.UserId, MandateRole.DIRECTOR, [MandatePermission.VIEW, MandatePermission.APPROVE_PAYMENTS]);

    private static async Task<Company> DualSignatureCompanyAsync()
    {
        var c = await CompanyAsync();
        await ReplaceAsync(c, true, AdminItem(c), AccountantItem(c), DirectorItem(c));
        return c;
    }

    private static async Task<PaymentView> AccountantSubmitsAsync(Company c, decimal amount = 1_000m)
    {
        var draft = await c.F.Payments.CreateDraftAsync(c.Accountant.UserId, c.Accountant.CustomerId,
            new CreatePaymentCommand(c.Account.Id, PaymentType.SEPA, "Supplier GmbH", GermanIban, null, amount, "EUR", "Invoice 7"), "k1");
        return await c.F.Payments.SubmitAsync(c.Accountant.UserId, c.Accountant.CustomerId, draft.Payment.Id, null);
    }

    // ------------------------------------------------------------------ CBS-02

    [Fact]
    public async Task CBS01_CompanyAccount_OpenerBecomesAdmin()
    {
        var c = await CompanyAsync();

        c.Account.CustomerId.Should().Be(c.Entity.CustomerId);
        var mandate = c.F.Db.Mandates.Single();
        mandate.UserId.Should().Be(c.Admin.UserId);
        mandate.Role.Should().Be(MandateRole.ADMIN);
        c.F.Bus.OfType<MandateChangedEvent>().Should().ContainSingle(e => e.UserId == c.Admin.UserId);
    }

    [Fact]
    public async Task CBS01_CompanyAccount_OnlyTheRegisteredUserCanOpenIt()
    {
        var c = await CompanyAsync();
        await FluentActions.Invoking(() => c.F.Accounts.OpenAsync(c.Accountant.UserId, c.Accountant.CustomerId,
                AccountType.CURRENT, "EUR", c.Entity.CustomerId))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "PERMISSION_DENIED");
    }

    [Fact]
    public async Task CBS02_ReplaceMandates_SavesUsersAndPublishesMandateChanged()
    {
        var c = await CompanyAsync();

        var list = await ReplaceAsync(c, false, AdminItem(c), AccountantItem(c));

        list.Should().HaveCount(2);
        c.F.Bus.OfType<MandateChangedEvent>().Should().Contain(e => e.UserId == c.Accountant.UserId && e.Role == MandateRole.ACCOUNTANT);
        // The accountant now sees the company account, with its permissions.
        var accounts = await c.F.Accounts.ListAsync(c.Accountant.UserId, c.Accountant.CustomerId);
        accounts.Should().ContainSingle(a => a.Account.Id == c.Account.Id)
            .Which.Permissions.Should().Contain(MandatePermission.CREATE_PAYMENTS);
    }

    [Fact]
    public async Task CBS02_RemovedMandate_LosesAccessAndIsAnnouncedWithNoPermissions()
    {
        var c = await CompanyAsync();
        await ReplaceAsync(c, false, AdminItem(c), AccountantItem(c));
        c.F.Clock.Advance(TimeSpan.FromMinutes(1));
        await ReplaceAsync(c, false, AdminItem(c));

        await FluentActions.Invoking(() => c.F.Accounts.GetAsync(c.Accountant.UserId, c.Accountant.CustomerId, c.Account.Id))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "ACCOUNT_NOT_FOUND");
        c.F.Bus.OfType<MandateChangedEvent>().Last(e => e.UserId == c.Accountant.UserId).Permissions.Should().BeEmpty();
    }

    [Fact]
    public async Task F1_1C_LastAdmin_CannotBeRemoved()
    {
        var c = await CompanyAsync();
        await FluentActions.Invoking(() => ReplaceAsync(c, false, AccountantItem(c)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "LAST_ADMIN");
    }

    [Fact]
    public async Task F1_1C_DualSignature_NeedsAnApprover()
    {
        var c = await CompanyAsync();
        var adminWithoutApprove = new MandateItem(c.Admin.UserId, MandateRole.ADMIN, [MandatePermission.VIEW]);
        await FluentActions.Invoking(() => ReplaceAsync(c, true, adminWithoutApprove, AccountantItem(c)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "LAST_ADMIN");
    }

    [Fact]
    public async Task F1_1A_UserWithoutApprovedKyc_IsRejected()
    {
        var c = await CompanyAsync();
        var pending = await c.F.AddCustomerAsync(kyc: "IN_PROGRESS");
        await FluentActions.Invoking(() => ReplaceAsync(c, false, AdminItem(c),
                new MandateItem(pending.UserId, MandateRole.ACCOUNTANT, [MandatePermission.VIEW])))
            .Should().ThrowAsync<EBankException>()
            .Where(e => e.Code == "MANDATE_USER_INVALID" && e.Message == "Assigned user must have an active and verified KYC status.");
    }

    [Fact]
    public async Task F1_1B_WithoutValidCode_NothingIsSaved()
    {
        var c = await CompanyAsync();
        await FluentActions.Invoking(() => c.F.Mandates.ReplaceAsync(c.Admin.UserId, c.Admin.CustomerId, c.Account.Id,
                false, [AdminItem(c), AccountantItem(c)], "wrong-token"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");
        c.F.Db.Mandates.Count().Should().Be(1);
    }

    [Fact]
    public async Task CBS02_OnlyAnAdminCanChangeMandates()
    {
        var c = await CompanyAsync();
        await ReplaceAsync(c, false, AdminItem(c), AccountantItem(c));
        await FluentActions.Invoking(() => c.F.Mandates.EnsureCanChangeAsync(c.Accountant.UserId, c.Accountant.CustomerId, c.Account.Id))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "PERMISSION_DENIED");
    }

    [Fact]
    public async Task CBS02_IndividualAccount_HasNoMandates()
    {
        var f = new TestFixture();
        var person = await f.AddCustomerAsync();
        var account = await f.AddAccountAsync(person, 0m);
        // An individual owns the account but is not a mandate ADMIN.
        await FluentActions.Invoking(() => f.Mandates.ReplaceAsync(person.UserId, person.CustomerId, account.Id, false, [], "t"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "PERMISSION_DENIED");
    }

    [Fact]
    public async Task CBS02_UserWithoutCreatePayments_CannotCreatePayment()
    {
        var c = await CompanyAsync();
        await ReplaceAsync(c, false, AdminItem(c), DirectorItem(c));
        await FluentActions.Invoking(() => c.F.Payments.CreateDraftAsync(c.Director.UserId, c.Director.CustomerId,
                new CreatePaymentCommand(c.Account.Id, PaymentType.SEPA, "X", GermanIban, null, 10m, "EUR", "x"), "k"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "PERMISSION_DENIED");
    }

    // ------------------------------------------------------------------ PAY-04

    [Fact]
    public async Task BR07_DualSignature_SubmitCreatesPendingApprovalWithHoldAndNotifiesApprovers()
    {
        var c = await DualSignatureCompanyAsync();

        var result = await AccountantSubmitsAsync(c);

        result.Payment.Status.Should().Be(PaymentStatus.PENDING_APPROVAL);
        result.Payment.ExpiresAt.Should().Be(c.F.Clock.UtcNow.AddDays(7));
        c.F.Db.Holds.Single().Status.Should().Be(HoldStatus.ACTIVE);
        c.F.Db.Transactions.Should().BeEmpty();
        c.F.Gateway.Sent.Should().BeEmpty();
        // Admin and Director hold APPROVE_PAYMENTS.
        c.F.Bus.OfType<PaymentPendingApprovalEvent>().Select(e => e.UserId)
            .Should().BeEquivalentTo([c.Admin.UserId, c.Director.UserId]);
    }

    [Fact]
    public async Task F3_3C_CreatorCannotApprove()
    {
        var c = await DualSignatureCompanyAsync();
        // The admin creates the payment (has CREATE_PAYMENTS and APPROVE_PAYMENTS).
        var draft = await c.F.Payments.CreateDraftAsync(c.Admin.UserId, c.Admin.CustomerId,
            new CreatePaymentCommand(c.Account.Id, PaymentType.SEPA, "S", GermanIban, null, 100m, "EUR", "x"), "k2");
        await c.F.Payments.SubmitAsync(c.Admin.UserId, c.Admin.CustomerId, draft.Payment.Id, null);

        await FluentActions.Invoking(() => c.F.Payments.EnsureCanApproveAsync(c.Admin.UserId, c.Admin.CustomerId, draft.Payment.Id))
            .Should().ThrowAsync<EBankException>()
            .Where(e => e.Code == "SAME_USER_APPROVAL" && e.Message == "A payment cannot be approved by the user who created it.");
    }

    [Fact]
    public async Task F3_DirectorApproves_WithCode_PaymentIsExecuted()
    {
        var c = await DualSignatureCompanyAsync();
        var pending = await AccountantSubmitsAsync(c);
        var token = await c.F.ScaTokenAsync(c.Director.UserId, OtpPurpose.PAYMENT_APPROVAL, pending.Payment.Id);

        var result = await c.F.Payments.ApproveAsync(c.Director.UserId, c.Director.CustomerId, pending.Payment.Id, token);

        result.Payment.Status.Should().Be(PaymentStatus.EXECUTED);
        result.Payment.ApprovedById.Should().Be(c.Director.UserId);
        c.F.Db.Holds.Single().Status.Should().Be(HoldStatus.CONSUMED);
        c.F.Db.Accounts.Single(a => a.Id == c.Account.Id).Balance.Should().Be(5_000m - 1_000.20m);
        c.F.Aml.Requests.Single().InitiatedByUserId.Should().Be(c.Accountant.UserId); // BR-14: the creator
    }

    [Fact]
    public async Task F3_3D_ApproveWithoutValidCode_KeepsPendingApproval()
    {
        var c = await DualSignatureCompanyAsync();
        var pending = await AccountantSubmitsAsync(c);

        await FluentActions.Invoking(() => c.F.Payments.ApproveAsync(c.Director.UserId, c.Director.CustomerId, pending.Payment.Id, null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_REQUIRED");
        c.F.Db.Payments.Single().Status.Should().Be(PaymentStatus.PENDING_APPROVAL);
    }

    [Fact]
    public async Task F3_3A_Reject_ReleasesHoldAndNotifiesCreator()
    {
        var c = await DualSignatureCompanyAsync();
        var pending = await AccountantSubmitsAsync(c);

        var result = await c.F.Payments.RejectAsync(c.Director.UserId, c.Director.CustomerId, pending.Payment.Id, "Wrong supplier");

        result.Payment.Status.Should().Be(PaymentStatus.REJECTED);
        c.F.Db.Holds.Single().Status.Should().Be(HoldStatus.RELEASED);
        c.F.Bus.OfType<PaymentRejectedEvent>().Should().ContainSingle(e =>
            e.UserId == c.Accountant.UserId && e.Reason == PaymentRejectedReason.REJECTED);
    }

    [Fact]
    public async Task F3_3A_Reject_NeedsReason()
    {
        var c = await DualSignatureCompanyAsync();
        var pending = await AccountantSubmitsAsync(c);
        await FluentActions.Invoking(() => c.F.Payments.RejectAsync(c.Director.UserId, c.Director.CustomerId, pending.Payment.Id, " "))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    [Fact]
    public async Task F3_3B_AfterSevenDays_PaymentExpiresAndHoldIsReleased()
    {
        var c = await DualSignatureCompanyAsync();
        await AccountantSubmitsAsync(c);

        c.F.Clock.Advance(TimeSpan.FromDays(7));
        (await c.F.Payments.ExpirePendingApprovalsAsync()).Should().Be(1);

        c.F.Db.Payments.Single().Status.Should().Be(PaymentStatus.EXPIRED);
        c.F.Db.Holds.Single().Status.Should().Be(HoldStatus.RELEASED);
        c.F.Bus.OfType<PaymentRejectedEvent>().Should().ContainSingle(e => e.Reason == PaymentRejectedReason.EXPIRED);
    }

    [Fact]
    public async Task BR04_DualSignatureSubmit_NeedsNoCodeEvenAbove500()
    {
        var c = await DualSignatureCompanyAsync();
        var result = await AccountantSubmitsAsync(c, 2_000m);
        result.Payment.Status.Should().Be(PaymentStatus.PENDING_APPROVAL);
    }

    [Fact]
    public async Task PAY04_PendingApprovals_AreListedForTheApprover()
    {
        var c = await DualSignatureCompanyAsync();
        await AccountantSubmitsAsync(c);

        var (items, total) = await c.F.Payments.ListAsync(c.Director.UserId, c.Director.CustomerId,
            PaymentStatus.PENDING_APPROVAL, null, 1, 50);

        total.Should().Be(1);
        items.Single().Payment.CreatedById.Should().Be(c.Accountant.UserId);
    }
}

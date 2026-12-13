using System.Text;
using EBank.Aml.Contracts.Internal;
using EBank.BuildingBlocks.Errors;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Contracts.Internal;
using EBank.Cbs.Domain;
using EBank.Cbs.Infrastructure;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using FluentAssertions;

namespace EBank.Cbs.Tests;

/// <summary>CBS-03 (history and statements), PAY-05 (saved recipients), CBS-05 (account administration), scheduler jobs.</summary>
public sealed class StatementBeneficiaryAdminTests
{
    private const string GermanIban = "DE89370400440532013000";
    private static readonly HistoryFilter NoFilter = new(null, null, null, null, null, null);

    private sealed record Setup(TestFixture F, CustomerReplica Payer, Account Source, CustomerReplica Payee, Account Target);

    private static async Task<Setup> TwoAccountsAsync(decimal balance = 2_000m)
    {
        var f = new TestFixture();
        var payer = await f.AddCustomerAsync();
        var payee = await f.AddCustomerAsync();
        return new Setup(f, payer, await f.AddAccountAsync(payer, balance), payee, await f.AddAccountAsync(payee, 0m));
    }

    private static async Task<PaymentView> PayAsync(Setup s, decimal amount, string purpose = "Rent", string key = "k",
        PaymentType type = PaymentType.INTERNAL, bool save = false)
    {
        var iban = type == PaymentType.INTERNAL ? s.Target.Iban : GermanIban;
        var draft = await s.F.Payments.CreateDraftAsync(s.Payer.UserId, s.Payer.CustomerId,
            new CreatePaymentCommand(s.Source.Id, type, "Ona Onaitė", iban, null, amount, "EUR", purpose, save), key);
        return await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);
    }

    // ------------------------------------------------------------------ CBS-03

    [Fact]
    public async Task BR11_RecipientHistory_ShowsInternalTransferAsCredit()
    {
        var s = await TwoAccountsAsync();
        await PayAsync(s, 100m);

        var payer = await s.F.Statements.GetHistoryAsync(s.Payer.UserId, s.Payer.CustomerId, s.Source.Id, NoFilter, 1, 50);
        var payee = await s.F.Statements.GetHistoryAsync(s.Payee.UserId, s.Payee.CustomerId, s.Target.Id, NoFilter, 1, 50);

        payer.Items.Single().Amount.Should().Be(-100m);
        payee.Items.Single().Amount.Should().Be(100m);
        payee.Items.Single().CounterpartyIban.Should().Be(s.Source.Iban);
    }

    [Fact]
    public async Task CBS03_History_FiltersByTypeAmountAndSearch()
    {
        var s = await TwoAccountsAsync();
        await PayAsync(s, 50m, "Rent", "k1");
        await PayAsync(s, 200m, "Groceries", "k2");
        await PayAsync(s, 30m, "Invoice 9", "k3", PaymentType.SEPA);

        async Task<int> CountAsync(HistoryFilter filter) =>
            (await s.F.Statements.GetHistoryAsync(s.Payer.UserId, s.Payer.CustomerId, s.Source.Id, filter, 1, 50)).Total;

        (await CountAsync(NoFilter)).Should().Be(3);
        (await CountAsync(NoFilter with { Type = TransactionType.SEPA })).Should().Be(1);
        (await CountAsync(NoFilter with { MinAmount = 40m, MaxAmount = 100m })).Should().Be(1);
        (await CountAsync(NoFilter with { Query = "groc" })).Should().Be(1);
        (await CountAsync(NoFilter with { From = s.F.Clock.UtcNow.AddMinutes(1) })).Should().Be(0);
    }

    [Fact]
    public async Task CBS03_History_PageSizeIsAtMost50()
    {
        var s = await TwoAccountsAsync();
        var page = await s.F.Statements.GetHistoryAsync(s.Payer.UserId, s.Payer.CustomerId, s.Source.Id, NoFilter, 1, 500);
        page.Size.Should().Be(50);
    }

    [Fact]
    public async Task CBS03_History_OfAnotherCustomersAccount_IsNotFound()
    {
        var s = await TwoAccountsAsync();
        await FluentActions.Invoking(() => s.F.Statements.GetHistoryAsync(s.Payee.UserId, s.Payee.CustomerId, s.Source.Id, NoFilter, 1, 50))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "ACCOUNT_NOT_FOUND");
    }

    [Fact]
    public async Task CBS03_CsvStatement_HasHeaderAndRows()
    {
        var s = await TwoAccountsAsync();
        await PayAsync(s, 100m, "=SUM(A1)"); // formula text is neutralised

        var file = await s.F.Statements.ExportAsync(s.Payer.UserId, s.Payer.CustomerId, s.Source.Id, NoFilter, "csv");

        file.ContentType.Should().StartWith("text/csv");
        var text = Encoding.UTF8.GetString(file.Content).TrimStart('﻿');
        text.Should().StartWith("date,type,status,amount,currency");
        text.Should().Contain("INTERNAL,COMPLETED,-100.00,EUR");
        text.Should().Contain("'=SUM(A1)");
    }

    [Fact]
    public async Task CBS03_PdfStatement_IsAPdfFile()
    {
        var s = await TwoAccountsAsync();
        await PayAsync(s, 100m);

        var file = await s.F.Statements.ExportAsync(s.Payer.UserId, s.Payer.CustomerId, s.Source.Id, NoFilter, "pdf");

        file.ContentType.Should().Be("application/pdf");
        Encoding.Latin1.GetString(file.Content).Should().StartWith("%PDF-1.4").And.Contain("-100.00").And.EndWith("%%EOF\n");
    }

    [Fact]
    public async Task CBS03_Statement_UnknownFormat_IsRejected()
    {
        var s = await TwoAccountsAsync();
        await FluentActions.Invoking(() => s.F.Statements.ExportAsync(s.Payer.UserId, s.Payer.CustomerId, s.Source.Id, NoFilter, "xls"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    // ------------------------------------------------------------------ PAY-05

    [Fact]
    public async Task PAY05_SavedRecipients_CreateSearchUpdateDelete()
    {
        var f = new TestFixture();
        var c = await f.AddCustomerAsync();

        var b = await f.Beneficiaries.CreateAsync(c.CustomerId, "Hans Müller", GermanIban, "cobadeffxxx");
        b.SwiftBic.Should().Be("COBADEFFXXX");
        (await f.Beneficiaries.ListAsync(c.CustomerId, "müller")).Should().ContainSingle();
        (await f.Beneficiaries.ListAsync(c.CustomerId, "nobody")).Should().BeEmpty();

        await f.Beneficiaries.UpdateAsync(c.CustomerId, b.Id, "Hans M.", GermanIban, null);
        (await f.Beneficiaries.ListAsync(c.CustomerId, null)).Single().Name.Should().Be("Hans M.");

        await f.Beneficiaries.DeleteAsync(c.CustomerId, b.Id);
        (await f.Beneficiaries.ListAsync(c.CustomerId, null)).Should().BeEmpty();
    }

    [Fact]
    public async Task PAY05_SameIbanTwice_IsRejected()
    {
        var f = new TestFixture();
        var c = await f.AddCustomerAsync();
        await f.Beneficiaries.CreateAsync(c.CustomerId, "A", GermanIban, null);
        await FluentActions.Invoking(() => f.Beneficiaries.CreateAsync(c.CustomerId, "B", GermanIban, null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "INVALID_STATE");
    }

    [Fact]
    public async Task PAY05_SaveRecipient_CreatesBeneficiaryWhenPaymentIsSubmitted()
    {
        var s = await TwoAccountsAsync();
        await PayAsync(s, 10m, save: true);
        (await s.F.Beneficiaries.ListAsync(s.Payer.CustomerId, null)).Single().Iban.Should().Be(s.Target.Iban);
    }

    [Fact]
    public async Task PAY05_OtherCustomersRecipient_CannotBeChanged()
    {
        var f = new TestFixture();
        var a = await f.AddCustomerAsync();
        var b = await f.AddCustomerAsync();
        var saved = await f.Beneficiaries.CreateAsync(a.CustomerId, "A", GermanIban, null);
        await FluentActions.Invoking(() => f.Beneficiaries.DeleteAsync(b.CustomerId, saved.Id))
            .Should().ThrowAsync<EBankException>().Where(e => e.StatusCode == 404);
    }

    // ------------------------------------------------------------------ CBS-05

    private static readonly Guid Employee = DefaultEmployees.SupportUserId;

    [Fact]
    public async Task CBS05_Freeze_BlocksOutgoingPaymentsAndWritesAuditLog()
    {
        var s = await TwoAccountsAsync();

        await s.F.Admin.ChangeStatusAsync(Employee, "SUPPORT", s.Source.Id, AccountStatus.FROZEN, "Customer request");

        s.F.Bus.OfType<AccountStatusChangedEvent>().Should().ContainSingle(e =>
            e.OldStatus == AccountStatus.OPEN && e.NewStatus == AccountStatus.FROZEN && e.UserId == s.Payer.UserId);
        await FluentActions.Invoking(() => PayAsync(s, 10m))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "ACCOUNT_NOT_OPEN"); // BR-08
        var view = await s.F.Admin.GetAsync(s.Source.Id);
        view.AuditLog.Single().NewValue.Should().Be("FROZEN: Customer request");
        view.AuditLog.Single().UserId.Should().Be(Employee.ToString());

        await s.F.Admin.ChangeStatusAsync(Employee, "SUPPORT", s.Source.Id, AccountStatus.OPEN, "Resolved");
        (await PayAsync(s, 10m)).Payment.Status.Should().Be(PaymentStatus.EXECUTED);
    }

    [Fact]
    public async Task BR09_Close_NeedsZeroBalanceAndNoActiveHold()
    {
        var s = await TwoAccountsAsync();
        await FluentActions.Invoking(() => s.F.Admin.ChangeStatusAsync(Employee, "SUPPORT", s.Source.Id, AccountStatus.CLOSED, "x"))
            .Should().ThrowAsync<EBankException>()
            .Where(e => e.Code == "ACCOUNT_NOT_EMPTY" && e.Message == "Account cannot be closed: balance must be zero and no active holds.");

        await s.F.Admin.ChangeStatusAsync(Employee, "SUPPORT", s.Target.Id, AccountStatus.CLOSED, "Customer request");
        s.F.Db.Accounts.Single(a => a.Id == s.Target.Id).Status.Should().Be(AccountStatus.CLOSED);
    }

    [Fact]
    public async Task F5_5B_InvalidStatusChange_IsRejected()
    {
        var s = await TwoAccountsAsync();
        await s.F.Admin.ChangeStatusAsync(Employee, "SUPPORT", s.Target.Id, AccountStatus.CLOSED, "x");
        await FluentActions.Invoking(() => s.F.Admin.ChangeStatusAsync(Employee, "SUPPORT", s.Target.Id, AccountStatus.FROZEN, "x"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "INVALID_STATE");
    }

    [Fact]
    public async Task F5_ReasonIsMandatory()
    {
        var s = await TwoAccountsAsync();
        await FluentActions.Invoking(() => s.F.Admin.ChangeStatusAsync(Employee, "SUPPORT", s.Source.Id, AccountStatus.FROZEN, ""))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    [Fact]
    public async Task F5_5C_DailyLimitAbove100000_NeedsAdmin()
    {
        var s = await TwoAccountsAsync();
        await FluentActions.Invoking(() => s.F.Admin.ChangeDailyLimitAsync(Employee, "SUPPORT", s.Source.Id, 150_000m, "VIP"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "PERMISSION_DENIED");

        var settings = await s.F.Admin.ChangeDailyLimitAsync(DefaultEmployees.AdminUserId, "ADMIN", s.Source.Id, 150_000m, "VIP");
        settings.DailyLimit.Should().Be(150_000m);
        (await s.F.Admin.GetAsync(s.Source.Id)).AuditLog.Single().OldValue.Should().Be("10000.00");
    }

    [Theory]
    [InlineData("COMPLIANCE")]
    [InlineData(null)]
    public async Task CBS05_OnlySupportOrAdmin(string? role)
    {
        var s = await TwoAccountsAsync();
        await FluentActions.Invoking(() => s.F.Admin.ChangeStatusAsync(Employee, role!, s.Source.Id, AccountStatus.FROZEN, "x"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "PERMISSION_DENIED");
    }

    [Fact]
    public async Task CBS05_AccountBox_ShowsActiveHolds()
    {
        var s = await TwoAccountsAsync();
        await s.F.Internal.CreateHoldAsync(new CreateHoldRequest(s.Source.Id, 40m, "EUR", HoldReferenceType.CARD_AUTHORIZATION,
            Guid.NewGuid(), s.F.Clock.UtcNow.AddDays(7)), "hold-1");

        var view = await s.F.Admin.FindByIbanAsync(s.Source.Iban);
        view.ActiveHoldCount.Should().Be(1);
        view.ActiveHoldTotal.Should().Be(40m);
        view.AvailableBalance.Should().Be(1_960m);
    }

    // ------------------------------------------------------------------ Scheduler

    [Fact]
    public async Task BR14_AmlUnavailableAbove1000_IsRetriedAndSettledWhenAmlAnswers()
    {
        var s = await TwoAccountsAsync(5_000m);
        s.F.Aml.Screen = _ => throw new TimeoutException();
        var draft = await s.F.Payments.CreateDraftAsync(s.Payer.UserId, s.Payer.CustomerId,
            new CreatePaymentCommand(s.Source.Id, PaymentType.INTERNAL, "O", s.Target.Iban, null, 1_500m, "EUR", "x"), "k");
        var token = await s.F.ScaTokenAsync(s.Payer.UserId, OtpPurpose.PAYMENT, draft.Payment.Id);
        var held = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, token);
        held.TransactionStatus.Should().Be(TransactionStatus.ON_HOLD);

        (await s.F.Payments.RetryAmlScreeningsAsync()).Should().Be(0); // not due yet

        s.F.Aml.Screen = _ => Task.FromResult(new ScreeningResponse(EBank.Aml.Contracts.Enums.ScreeningDecision.ALLOW, null, 0));
        s.F.Clock.Advance(TimeSpan.FromMinutes(1));
        (await s.F.Payments.RetryAmlScreeningsAsync()).Should().Be(1);

        s.F.Db.Payments.Single().Status.Should().Be(PaymentStatus.EXECUTED);
        s.F.Aml.Requests.Select(r => r.ReferenceId).Distinct().Should().ContainSingle(); // same referenceId
    }

    [Fact]
    public async Task BR14_AfterFiveFailedRetries_PublishesAmlScreeningFailedAndStaysOnHold()
    {
        var s = await TwoAccountsAsync(5_000m);
        s.F.Aml.Screen = _ => throw new TimeoutException();
        var draft = await s.F.Payments.CreateDraftAsync(s.Payer.UserId, s.Payer.CustomerId,
            new CreatePaymentCommand(s.Source.Id, PaymentType.INTERNAL, "O", s.Target.Iban, null, 1_500m, "EUR", "x"), "k");
        var token = await s.F.ScaTokenAsync(s.Payer.UserId, OtpPurpose.PAYMENT, draft.Payment.Id);
        await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, token);

        for (var i = 0; i < 6; i++)
        {
            s.F.Clock.Advance(TimeSpan.FromMinutes(1));
            await s.F.Payments.RetryAmlScreeningsAsync();
        }

        s.F.Aml.Requests.Should().HaveCount(1 + PaymentService.MaxAmlRetries);
        s.F.Bus.OfType<AmlScreeningFailedEvent>().Should().ContainSingle();
        s.F.Db.Transactions.Single().Status.Should().Be(TransactionStatus.ON_HOLD);
        s.F.Db.Holds.Single().Status.Should().Be(HoldStatus.ACTIVE);
    }

    [Fact]
    public async Task F4_4B_ExpiredCardHold_IsReleasedAndTransactionFailed()
    {
        var s = await TwoAccountsAsync();
        await s.F.Internal.CreateHoldAsync(new CreateHoldRequest(s.Source.Id, 40m, "EUR", HoldReferenceType.CARD_AUTHORIZATION,
            Guid.NewGuid(), s.F.Clock.UtcNow.AddDays(1)), "hold-1");

        (await s.F.Internal.ExpireCardHoldsAsync()).Should().Be(0);
        s.F.Clock.Advance(TimeSpan.FromDays(1));
        (await s.F.Internal.ExpireCardHoldsAsync()).Should().Be(1);

        s.F.Db.Holds.Single().Status.Should().Be(HoldStatus.RELEASED);
        s.F.Db.Transactions.Single().Status.Should().Be(TransactionStatus.FAILED);
    }

    [Fact]
    public async Task BR06_DailyRates_AreLoadedOncePerDay()
    {
        var f = new TestFixture();
        await f.Pricing.LoadDailyRatesAsync();
        await f.Pricing.LoadDailyRatesAsync();
        f.Db.FxRates.Count().Should().Be(2); // USD and GBP

        f.Clock.Advance(TimeSpan.FromDays(1));
        await f.Pricing.LoadDailyRatesAsync();
        f.Db.FxRates.Count().Should().Be(4);
    }

    // ------------------------------------------------------------------ CBS-06 employees

    [Fact]
    public async Task F6_EmployeeLogin_PutsRoleIntoTheToken()
    {
        var f = new TestFixture();
        f.Crm.Authenticate = _ => new AuthenticateUserResponse(DefaultEmployees.SupportUserId, UserStatus.ACTIVE, Guid.Empty, CustomerStatus.ACTIVE);

        var challengeId = await f.Auth.LoginAsync("support@ebank.lt", "pw", "Office PC");
        var tokens = await f.Auth.VerifyLoginAsync(challengeId, f.LastCode(DefaultEmployees.SupportUserId));

        var jwt = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(tokens.AccessToken);
        jwt.GetClaim("role").Value.Should().Be("SUPPORT");
        jwt.Claims.Should().NotContain(c => c.Type == "customer_id");
    }

    [Fact]
    public async Task F6_CustomerLogin_HasNoRoleClaim()
    {
        var f = new TestFixture();
        var userId = Guid.NewGuid();
        f.Crm.Authenticate = _ => new AuthenticateUserResponse(userId, UserStatus.ACTIVE, Guid.NewGuid(), CustomerStatus.ACTIVE);

        var challengeId = await f.Auth.LoginAsync("a@b.lt", "pw", "Phone");
        var tokens = await f.Auth.VerifyLoginAsync(challengeId, f.LastCode(userId));

        new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(tokens.AccessToken).Claims.Should().NotContain(c => c.Type == "role");
    }
}

using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;
using EBank.Aml.Contracts.Internal;
using EBank.BuildingBlocks.Errors;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;
using FluentAssertions;

namespace EBank.Cbs.Tests;

public sealed class PaymentTests
{
    private sealed record Setup(TestFixture F, CustomerReplica Payer, Account Source, CustomerReplica Payee, Account Target);

    private static async Task<Setup> TwoAccountsAsync(decimal sourceBalance = 2_000m)
    {
        var f = new TestFixture();
        var payer = await f.AddCustomerAsync();
        var payee = await f.AddCustomerAsync();
        return new Setup(f, payer, await f.AddAccountAsync(payer, sourceBalance), payee, await f.AddAccountAsync(payee, 0m));
    }

    private static Task<PaymentView> DraftAsync(Setup s, decimal amount, string key = "key-1") =>
        s.F.Payments.CreateDraftAsync(s.Payer.UserId, s.Payer.CustomerId,
            new CreatePaymentCommand(s.Source.Id, PaymentType.INTERNAL, "Ona Onaitė", s.Target.Iban, null, amount, "EUR", "Rent"), key);

    [Fact]
    public async Task PAY01_Draft_HasZeroFeeAndTotalDebitEqualToAmount()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 100m);

        draft.Payment.Status.Should().Be(PaymentStatus.DRAFT);
        draft.Payment.Fee.Should().Be(0m);          // BR-05
        draft.Payment.TotalDebit.Should().Be(100m);
    }

    [Fact]
    public async Task PAY01_InternalTransfer_MovesMoneyAndPublishesOneEventPerParty()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 100m);

        var result = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);

        result.Payment.Status.Should().Be(PaymentStatus.EXECUTED);
        result.TransactionStatus.Should().Be(TransactionStatus.COMPLETED);
        (await s.F.Internal.GetAccountAsync(s.Source.Id))!.Balance.Should().Be(1_900m);
        (await s.F.Internal.GetAccountAsync(s.Target.Id))!.Balance.Should().Be(100m);
        s.F.Db.Holds.Single().Status.Should().Be(HoldStatus.CONSUMED);

        var tx = s.F.Db.Transactions.Single(); // BR-11: one transaction on the source account
        tx.Amount.Should().Be(-100m);
        tx.ToAccountId.Should().Be(s.Target.Id);

        var events = s.F.Bus.OfType<TransactionCompletedEvent>().ToList();
        events.Should().HaveCount(2);
        events.Should().ContainSingle(e => e.Direction == TransactionDirection.OUTGOING && e.UserId == s.Payer.UserId);
        events.Should().ContainSingle(e => e.Direction == TransactionDirection.INCOMING && e.UserId == s.Payee.UserId);
    }

    [Fact]
    public async Task BR14_Submit_ScreensTheTransactionWithAml()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 100m);
        await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);

        var request = s.F.Aml.Requests.Single();
        request.ReferenceId.Should().Be(s.F.Db.Transactions.Single().Id);
        request.InitiatedByUserId.Should().Be(s.Payer.UserId);
        request.AmountEur.Should().Be("100.00");
        request.Direction.Should().Be("OUTGOING");
    }

    [Fact]
    public async Task BR04_PaymentAbove500_RequiresScaToken()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 600m);

        await s.F.Invoking(x => x.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_REQUIRED");

        var token = await s.F.ScaTokenAsync(s.Payer.UserId, OtpPurpose.PAYMENT, draft.Payment.Id);
        var result = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, token);
        result.Payment.Status.Should().Be(PaymentStatus.EXECUTED);
    }

    [Fact]
    public async Task BR04_PaymentOf500_DoesNotNeedSca()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 500m);
        var result = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);
        result.Payment.Status.Should().Be(PaymentStatus.EXECUTED);
    }

    [Fact]
    public async Task F2_2A_InsufficientFunds_FailsThePaymentWithoutHold()
    {
        var s = await TwoAccountsAsync(sourceBalance: 50m);
        var draft = await DraftAsync(s, 100m);

        await s.F.Invoking(x => x.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "INSUFFICIENT_FUNDS");

        (await s.F.Repository.GetPaymentAsync(draft.Payment.Id))!.Status.Should().Be(PaymentStatus.FAILED);
        s.F.Db.Holds.Should().BeEmpty();
    }

    [Fact]
    public async Task F2_2C_AmlHold_KeepsTransactionOnHoldAndBalanceUntouched()
    {
        var s = await TwoAccountsAsync();
        s.F.Aml.Screen = _ => Task.FromResult(new ScreeningResponse(ScreeningDecision.HOLD, Guid.NewGuid(), 80));
        var draft = await DraftAsync(s, 100m);

        var result = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);

        result.TransactionStatus.Should().Be(TransactionStatus.ON_HOLD);
        result.Payment.Status.Should().Be(PaymentStatus.DRAFT); // §8.6: keeps its status while processed
        (await s.F.Internal.GetAccountAsync(s.Source.Id))!.Balance.Should().Be(2_000m);
        (await s.F.Internal.GetAccountAsync(s.Source.Id))!.AvailableBalance.Should().Be(1_900m);
        s.F.Bus.OfType<TransactionCompletedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task F2_2C_TransactionReleased_SettlesTheOnHoldPayment()
    {
        var s = await TwoAccountsAsync();
        s.F.Aml.Screen = _ => Task.FromResult(new ScreeningResponse(ScreeningDecision.HOLD, Guid.NewGuid(), 80));
        var draft = await DraftAsync(s, 100m);
        await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);
        var txId = s.F.Db.Transactions.Single().Id;

        var handler = new TransactionReleasedHandler(s.F.Repository, s.F.Payments);
        var eventId = Guid.NewGuid();
        await handler.HandleAsync(eventId, new TransactionReleasedEvent(txId, s.Payer.CustomerId, Guid.NewGuid()));
        await handler.HandleAsync(eventId, new TransactionReleasedEvent(txId, s.Payer.CustomerId, Guid.NewGuid())); // duplicate

        (await s.F.Repository.GetPaymentAsync(draft.Payment.Id))!.Status.Should().Be(PaymentStatus.EXECUTED);
        (await s.F.Internal.GetAccountAsync(s.Target.Id))!.Balance.Should().Be(100m);
        s.F.Bus.OfType<TransactionCompletedEvent>().Should().HaveCount(2);
    }

    [Fact]
    public async Task F2_2C_TransactionRejected_ReleasesHoldAndFailsPayment()
    {
        var s = await TwoAccountsAsync();
        s.F.Aml.Screen = _ => Task.FromResult(new ScreeningResponse(ScreeningDecision.HOLD, Guid.NewGuid(), 80));
        var draft = await DraftAsync(s, 100m);
        await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);
        var txId = s.F.Db.Transactions.Single().Id;

        await new TransactionRejectedHandler(s.F.Repository, s.F.Payments)
            .HandleAsync(Guid.NewGuid(), new TransactionRejectedEvent(txId, s.Payer.CustomerId, s.Payer.UserId, Guid.NewGuid()));

        (await s.F.Repository.GetPaymentAsync(draft.Payment.Id))!.Status.Should().Be(PaymentStatus.FAILED);
        (await s.F.Repository.GetTransactionAsync(txId))!.Status.Should().Be(TransactionStatus.REJECTED);
        (await s.F.Internal.GetAccountAsync(s.Source.Id))!.AvailableBalance.Should().Be(2_000m);
        s.F.Bus.Published.OfType<TransactionFailedEvent>().Should().BeEmpty(); // AML-11: no reason shown
    }

    [Fact]
    public async Task F2_ReleasedEvent_IsIgnoredForATransactionThatIsNotOnHold()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 100m);
        await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);
        var txId = s.F.Db.Transactions.Single().Id;

        await new TransactionReleasedHandler(s.F.Repository, s.F.Payments)
            .HandleAsync(Guid.NewGuid(), new TransactionReleasedEvent(txId, s.Payer.CustomerId, Guid.NewGuid()));

        (await s.F.Internal.GetAccountAsync(s.Target.Id))!.Balance.Should().Be(100m); // not credited twice
    }

    [Fact]
    public async Task BR14_AmlUnavailable_Above1000_HoldsTheTransaction()
    {
        var s = await TwoAccountsAsync(sourceBalance: 5_000m);
        s.F.Aml.Screen = _ => throw new EBankException("SERVICE_UNAVAILABLE", "down", 503);
        var draft = await DraftAsync(s, 1_000.01m);
        var token = await s.F.ScaTokenAsync(s.Payer.UserId, OtpPurpose.PAYMENT, draft.Payment.Id);

        var result = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, token);

        result.TransactionStatus.Should().Be(TransactionStatus.ON_HOLD);
    }

    [Fact]
    public async Task BR14_AmlUnavailable_UpTo1000_ExecutesThePayment()
    {
        var s = await TwoAccountsAsync();
        s.F.Aml.Screen = _ => throw new EBankException("SERVICE_UNAVAILABLE", "down", 503);
        var draft = await DraftAsync(s, 1_000m);
        var token = await s.F.ScaTokenAsync(s.Payer.UserId, OtpPurpose.PAYMENT, draft.Payment.Id);

        var result = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, token);

        result.Payment.Status.Should().Be(PaymentStatus.EXECUTED);
    }

    [Fact]
    public async Task BR14_AmlTimeoutAfterTwoSeconds_IsTreatedAsUnavailable()
    {
        var s = await TwoAccountsAsync(sourceBalance: 5_000m);
        s.F.Aml.Screen = async _ =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            return new ScreeningResponse(ScreeningDecision.ALLOW, null, 0);
        };
        var draft = await DraftAsync(s, 2_000m);
        var token = await s.F.ScaTokenAsync(s.Payer.UserId, OtpPurpose.PAYMENT, draft.Payment.Id);

        var result = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, token);

        result.TransactionStatus.Should().Be(TransactionStatus.ON_HOLD);
    }

    [Fact]
    public async Task BR12_RepeatedIdempotencyKey_ReturnsTheSameDraft()
    {
        var s = await TwoAccountsAsync();
        var first = await DraftAsync(s, 100m, "same");
        var second = await DraftAsync(s, 100m, "same");

        second.Payment.Id.Should().Be(first.Payment.Id);
        s.F.Db.Payments.Count().Should().Be(1);
    }

    [Fact]
    public async Task PAY01_RepeatedSubmit_DoesNotMoveMoneyTwice()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 100m);
        await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);
        await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);

        (await s.F.Internal.GetAccountAsync(s.Source.Id))!.Balance.Should().Be(1_900m);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10.001)]
    public async Task BR10_InvalidAmount_IsRejected(double amount)
    {
        var s = await TwoAccountsAsync();
        await s.F.Invoking(x => DraftAsync(s, (decimal)amount))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    [Fact]
    public async Task BR01_InvalidBeneficiaryIban_IsRejected()
    {
        var s = await TwoAccountsAsync();
        await s.F.Invoking(x => x.Payments.CreateDraftAsync(s.Payer.UserId, s.Payer.CustomerId,
                new CreatePaymentCommand(s.Source.Id, PaymentType.INTERNAL, "Ona", "LT000000000000000000", null, 10m, "EUR", "Rent"), "k"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "INVALID_IBAN");
    }

    [Fact]
    public async Task BR08_RestrictedCustomer_CannotPay()
    {
        var f = new TestFixture();
        var payer = await f.AddCustomerAsync(status: "RESTRICTED");
        var payee = await f.AddCustomerAsync();
        var source = await f.AddAccountAsync(payer, 100m);
        var target = await f.AddAccountAsync(payee, 0m);

        await f.Invoking(x => x.Payments.CreateDraftAsync(payer.UserId, payer.CustomerId,
                new CreatePaymentCommand(source.Id, PaymentType.INTERNAL, "Ona", target.Iban, null, 10m, "EUR", "Rent"), "k"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "CUSTOMER_RESTRICTED");
    }

    [Fact]
    public async Task PAY01_ThreeWrongCodes_FailPaymentWithScaFailed()
    {
        var s = await TwoAccountsAsync();
        var draft = await DraftAsync(s, 600m);
        var challengeId = await s.F.Sca.CreateOperationChallengeAsync(s.Payer.UserId, OtpPurpose.PAYMENT, draft.Payment.Id);
        var wrong = s.F.LastCode(s.Payer.UserId) == "000000" ? "111111" : "000000";

        for (var i = 0; i < ScaService.MaxAttempts; i++)
            await s.F.Invoking(x => x.Sca.VerifyOperationChallengeAsync(s.Payer.UserId, challengeId, wrong))
                .Should().ThrowAsync<EBankException>().Where(e => e.Code == "SCA_CODE_INVALID");

        s.F.Db.Payments.Single().Status.Should().Be(PaymentStatus.FAILED);           // F2 alternative 2B
        s.F.Db.Transactions.Single().Status.Should().Be(TransactionStatus.FAILED);
        s.F.Bus.OfType<TransactionFailedEvent>().Should().ContainSingle(e => e.Reason == TransactionFailedReason.SCA_FAILED);
        // A repeated submit returns the failed payment and moves no money (BR-12).
        var again = await s.F.Payments.SubmitAsync(s.Payer.UserId, s.Payer.CustomerId, draft.Payment.Id, null);
        again.Payment.Status.Should().Be(PaymentStatus.FAILED);
        (await s.F.Internal.GetAccountAsync(s.Source.Id))!.Balance.Should().Be(2_000m);
    }
}

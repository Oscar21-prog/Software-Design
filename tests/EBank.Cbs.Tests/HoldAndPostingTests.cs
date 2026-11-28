using EBank.BuildingBlocks.Errors;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Contracts.Internal;
using FluentAssertions;

namespace EBank.Cbs.Tests;

public sealed class HoldAndPostingTests
{
    private static CreateHoldRequest Hold(Guid accountId, decimal amount) =>
        new(accountId, amount, "EUR", HoldReferenceType.CARD_AUTHORIZATION, Guid.NewGuid(), null);

    [Fact]
    public async Task CBS04_CreateHold_ReservesFundsWithPendingCardTransaction()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m);

        var result = await f.Internal.CreateHoldAsync(Hold(account.Id, 30m), "key-1");

        var info = await f.Internal.GetAccountAsync(account.Id);
        info!.Balance.Should().Be(100m);          // BR-13: not deducted yet
        info.AvailableBalance.Should().Be(70m);   // BR-02
        var tx = await f.Repository.GetTransactionAsync(result.TransactionId);
        tx!.Status.Should().Be(TransactionStatus.PENDING);
        tx.Type.Should().Be(TransactionType.CARD);
        tx.Amount.Should().Be(-30m);              // BR-11
    }

    [Fact]
    public async Task BR02_Hold_AboveAvailableBalance_IsInsufficientFunds()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m);
        await f.Internal.CreateHoldAsync(Hold(account.Id, 80m), "key-1");

        await f.Invoking(x => x.Internal.CreateHoldAsync(Hold(account.Id, 30m), "key-2"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "INSUFFICIENT_FUNDS");
        f.Db.Holds.Count().Should().Be(1); // 4A: nothing is created
    }

    [Fact]
    public async Task BR03_Hold_AboveDailyLimit_IsDailyLimitExceeded()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 20_000m);
        await f.Internal.CreateHoldAsync(Hold(account.Id, 9_000m), "key-1");

        await f.Invoking(x => x.Internal.CreateHoldAsync(Hold(account.Id, 1_500m), "key-2"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "DAILY_LIMIT_EXCEEDED");
    }

    [Fact]
    public async Task BR12_RepeatedIdempotencyKey_ReturnsTheFirstHold()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m);
        var request = Hold(account.Id, 30m);

        var first = await f.Internal.CreateHoldAsync(request, "same-key");
        var second = await f.Internal.CreateHoldAsync(request, "same-key");

        second.Should().Be(first);
        f.Db.Holds.Count().Should().Be(1);
    }

    [Fact]
    public async Task BR13_Capture_DeductsBalanceConsumesHoldAndCompletesTransaction()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m);
        var hold = await f.Internal.CreateHoldAsync(Hold(account.Id, 30m), "key-1");

        var tx = await f.Internal.CaptureHoldAsync(hold.HoldId, new CaptureHoldRequest(25m));

        tx.Status.Should().Be(TransactionStatus.COMPLETED);
        tx.Amount.Should().Be(-25m);
        tx.CompletedAt.Should().NotBeNull();
        var info = await f.Internal.GetAccountAsync(account.Id);
        info!.Balance.Should().Be(75m);
        info.AvailableBalance.Should().Be(75m);
        (await f.Repository.GetHoldAsync(hold.HoldId))!.Status.Should().Be(HoldStatus.CONSUMED);
        f.Bus.OfType<TransactionCompletedEvent>().Should().BeEmpty(); // F4: none for card transactions
    }

    [Fact]
    public async Task CBS04_Capture_AboveReservedAmount_IsRejected()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m);
        var hold = await f.Internal.CreateHoldAsync(Hold(account.Id, 30m), "key-1");

        await f.Invoking(x => x.Internal.CaptureHoldAsync(hold.HoldId, new CaptureHoldRequest(31m)))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    [Fact]
    public async Task F4_4B_Cancel_ReleasesHoldAndFailsTransaction()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m);
        var hold = await f.Internal.CreateHoldAsync(Hold(account.Id, 30m), "key-1");

        await f.Internal.CancelHoldAsync(hold.HoldId);

        (await f.Repository.GetHoldAsync(hold.HoldId))!.Status.Should().Be(HoldStatus.RELEASED);
        (await f.Repository.GetTransactionAsync(hold.TransactionId))!.Status.Should().Be(TransactionStatus.FAILED);
        (await f.Internal.GetAccountAsync(account.Id))!.AvailableBalance.Should().Be(100m);
    }

    [Fact]
    public async Task F4_FrozenAccount_RejectsHolds()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m, AccountStatus.FROZEN);

        await f.Invoking(x => x.Internal.CreateHoldAsync(Hold(account.Id, 10m), "key-1"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "ACCOUNT_NOT_OPEN");
    }

    [Fact]
    public async Task F4_RestrictedCustomer_RejectsHolds()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(status: "RESTRICTED"), 100m);

        await f.Invoking(x => x.Internal.CreateHoldAsync(Hold(account.Id, 10m), "key-1"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "CUSTOMER_RESTRICTED");
    }

    [Fact]
    public async Task CBS04_LoanPayout_CreditsAccountAndPublishesTransactionCompleted()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync();
        var account = await f.AddAccountAsync(customer, 0m);
        var loanId = Guid.NewGuid();

        var tx = await f.Internal.CreditPostingAsync(new PostingRequest(account.Id, 5_000m, "EUR", TransactionType.LOAN, loanId), loanId.ToString());

        tx.Amount.Should().Be(5_000m);
        tx.Status.Should().Be(TransactionStatus.COMPLETED);
        (await f.Internal.GetAccountAsync(account.Id))!.Balance.Should().Be(5_000m);
        var evt = f.Bus.OfType<TransactionCompletedEvent>().Single();
        evt.Direction.Should().Be(TransactionDirection.INCOMING);
        evt.UserId.Should().Be(customer.UserId);
        evt.Type.Should().Be(TransactionType.LOAN);
    }

    [Fact]
    public async Task BR08_FrozenAccount_AcceptsCreditsButNotDebits()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m, AccountStatus.FROZEN);

        await f.Internal.CreditPostingAsync(new PostingRequest(account.Id, 10m, "EUR", TransactionType.LOAN, Guid.NewGuid()), "credit");
        await f.Invoking(x => x.Internal.DebitPostingAsync(new PostingRequest(account.Id, 10m, "EUR", TransactionType.LOAN, Guid.NewGuid()), "debit"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "ACCOUNT_NOT_OPEN");
    }

    [Fact]
    public async Task F4_4A_InstallmentWithoutFunds_IsInsufficientFundsAndCreatesNothing()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 50m);

        await f.Invoking(x => x.Internal.DebitPostingAsync(new PostingRequest(account.Id, 80m, "EUR", TransactionType.LOAN, Guid.NewGuid()), "debit"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "INSUFFICIENT_FUNDS");
        f.Db.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task CBS04_CardRepayment_DebitsWithoutTransactionCompleted()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 100m);
        var repaymentId = Guid.NewGuid();

        var tx = await f.Internal.DebitPostingAsync(new PostingRequest(account.Id, 40m, "EUR", TransactionType.CARD_REPAYMENT, repaymentId), repaymentId.ToString());

        tx.Amount.Should().Be(-40m);
        (await f.Internal.GetAccountAsync(account.Id))!.Balance.Should().Be(60m);
        f.Bus.OfType<TransactionCompletedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task CBS04_Transactions_AreFilteredByCompletedAtForAccounting()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 0m);
        var day = f.Clock.UtcNow;
        await f.Internal.CreditPostingAsync(new PostingRequest(account.Id, 10m, "EUR", TransactionType.LOAN, Guid.NewGuid()), "a");
        f.Clock.Advance(TimeSpan.FromDays(1));
        await f.Internal.CreditPostingAsync(new PostingRequest(account.Id, 20m, "EUR", TransactionType.LOAN, Guid.NewGuid()), "b");

        var list = await f.Internal.GetTransactionsAsync(new TransactionQuery(day.AddHours(-1), day.AddHours(23), null));

        list.Should().ContainSingle().Which.Amount.Should().Be(10m);
    }
}

using EBank.BuildingBlocks.Errors;
using EBank.Cbs.Application;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;
using FluentAssertions;

namespace EBank.Cbs.Tests;

/// <summary>PAY-06 (fee and FX quote), PAY-02 (SEPA), PAY-03 (SWIFT) and incoming gateway payments.</summary>
public sealed class PricingAndExternalPaymentTests
{
    private const string GermanIban = "DE89370400440532013000"; // valid mod-97, another bank
    private const string Bic = "COBADEFFXXX";

    private static async Task<(TestFixture F, CustomerReplica Payer, Account Source)> PayerAsync(decimal balance = 2_000m, string currency = "EUR")
    {
        var f = new TestFixture();
        var payer = await f.AddCustomerAsync();
        return (f, payer, await f.AddAccountAsync(payer, balance, currency: currency));
    }

    private static Task<PaymentView> DraftAsync(TestFixture f, CustomerReplica payer, Account source, PaymentType type,
        decimal amount, string currency = "EUR", string iban = GermanIban, string? bic = Bic, string purpose = "Invoice 42", string key = "k1") =>
        f.Payments.CreateDraftAsync(payer.UserId, payer.CustomerId,
            new CreatePaymentCommand(source.Id, type, "Hans Müller", iban, bic, amount, currency, purpose), key);

    // ------------------------------------------------------------------ PAY-06

    [Theory]
    [InlineData(PaymentType.SEPA, 0.20)]
    [InlineData(PaymentType.SWIFT, 5.00)]
    public async Task BR05_FeeIsAddedToTotalDebit(PaymentType type, decimal fee)
    {
        var (f, payer, source) = await PayerAsync();
        var draft = await DraftAsync(f, payer, source, type, 100m);

        draft.Payment.Fee.Should().Be(fee);
        draft.Payment.FxRate.Should().BeNull();
        draft.Payment.TotalDebit.Should().Be(100m + fee);
    }

    [Fact]
    public async Task BR06_OtherCurrency_UsesBankRatePlusOnePercentMarkup()
    {
        var (f, payer, source) = await PayerAsync();
        var draft = await DraftAsync(f, payer, source, PaymentType.SWIFT, 100m, currency: "USD");

        // 1 USD = 1 / 1.08 EUR; with 1.0 % markup = 0.935185 EUR.
        draft.Payment.FxRate.Should().Be(0.935185m);
        draft.Payment.TotalDebit.Should().Be(93.52m + 5.00m);
        draft.Payment.AmountEur.Should().Be(92.59m); // BR-14: without markup
    }

    [Fact]
    public async Task BR06_FeeOnNonEurAccount_IsConvertedAtQuotedRate()
    {
        var (f, payer, source) = await PayerAsync(currency: "USD");
        var draft = await DraftAsync(f, payer, source, PaymentType.SWIFT, 100m, currency: "USD");

        draft.Payment.FxRate.Should().BeNull();
        draft.Payment.Fee.Should().Be(5.45m); // 5.00 EUR * 1.08 * 1.01
        draft.Payment.TotalDebit.Should().Be(105.45m);
    }

    [Fact]
    public async Task BR06_SepaIsEurOnly()
    {
        var (f, payer, source) = await PayerAsync();
        await FluentActions.Invoking(() => DraftAsync(f, payer, source, PaymentType.SEPA, 100m, currency: "GBP"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    [Fact]
    public async Task PAY06_InternalTransferFromUsdAccount_DebitsConvertedAmountAndCreditsExactAmount()
    {
        var (f, payer, source) = await PayerAsync(currency: "USD");
        var payee = await f.AddCustomerAsync();
        var target = await f.AddAccountAsync(payee, 0m);

        var draft = await DraftAsync(f, payer, source, PaymentType.INTERNAL, 100m, iban: target.Iban, bic: null);
        draft.Payment.FxRate.Should().Be(1.0908m);
        draft.Payment.TotalDebit.Should().Be(109.08m);

        await f.Payments.SubmitAsync(payer.UserId, payer.CustomerId, draft.Payment.Id, null);
        f.Db.Accounts.Single(a => a.Id == source.Id).Balance.Should().Be(2_000m - 109.08m);
        f.Db.Accounts.Single(a => a.Id == target.Id).Balance.Should().Be(100m);
    }

    [Fact]
    public async Task PAY06_InternalTransfer_MustBeInRecipientAccountCurrency()
    {
        var (f, payer, source) = await PayerAsync();
        var payee = await f.AddCustomerAsync();
        var target = await f.AddAccountAsync(payee, 0m, currency: "GBP");

        await FluentActions.Invoking(() => DraftAsync(f, payer, source, PaymentType.INTERNAL, 10m, iban: target.Iban, bic: null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    // ------------------------------------------------------------------ PAY-02 / PAY-03 outgoing

    [Fact]
    public async Task PAY02_Sepa_IsSentToGatewayAndSettledWithFee()
    {
        var (f, payer, source) = await PayerAsync();
        var draft = await DraftAsync(f, payer, source, PaymentType.SEPA, 100m, bic: null);

        var result = await f.Payments.SubmitAsync(payer.UserId, payer.CustomerId, draft.Payment.Id, null);

        result.Payment.Status.Should().Be(PaymentStatus.EXECUTED);
        f.Gateway.Sent.Should().ContainSingle(m => m.Type == PaymentType.SEPA && m.CreditorIban == GermanIban);
        f.Db.Accounts.Single().Balance.Should().Be(2_000m - 100.20m);
        var tx = f.Db.Transactions.Single();
        tx.Type.Should().Be(TransactionType.SEPA);
        tx.Amount.Should().Be(-100m); // the fee stays on the payment (§8.10.2 transactions "with fee")
        tx.CounterpartyCountry.Should().Be("DE");
        f.Bus.OfType<TransactionCompletedEvent>().Should().ContainSingle(e =>
            e.Type == TransactionType.SEPA && e.Direction == TransactionDirection.OUTGOING && e.CounterpartyCountry == "DE");
    }

    [Fact]
    public async Task BR10_Swift_RequiresBic()
    {
        var (f, payer, source) = await PayerAsync();
        await FluentActions.Invoking(() => DraftAsync(f, payer, source, PaymentType.SWIFT, 100m, bic: null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
        await FluentActions.Invoking(() => DraftAsync(f, payer, source, PaymentType.SWIFT, 100m, bic: "ABC"))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    [Fact]
    public async Task PAY03_Swift_IsSettledThroughGateway()
    {
        var (f, payer, source) = await PayerAsync();
        var draft = await DraftAsync(f, payer, source, PaymentType.SWIFT, 100m);

        var result = await f.Payments.SubmitAsync(payer.UserId, payer.CustomerId, draft.Payment.Id, null);

        result.Payment.Status.Should().Be(PaymentStatus.EXECUTED);
        f.Gateway.Sent.Single().CreditorBic.Should().Be(Bic);
        f.Db.Accounts.Single().Balance.Should().Be(2_000m - 105m);
    }

    [Fact]
    public async Task F2_2E_GatewayError_ReleasesHoldAndPublishesTransactionFailed()
    {
        var (f, payer, source) = await PayerAsync();
        f.Gateway.Result = _ => Task.FromResult(GatewayResult.ERROR);
        var draft = await DraftAsync(f, payer, source, PaymentType.SEPA, 100m, bic: null);

        var result = await f.Payments.SubmitAsync(payer.UserId, payer.CustomerId, draft.Payment.Id, null);

        result.Payment.Status.Should().Be(PaymentStatus.FAILED);
        result.TransactionStatus.Should().Be(TransactionStatus.FAILED);
        f.Db.Holds.Single().Status.Should().Be(HoldStatus.RELEASED);
        f.Db.Accounts.Single().Balance.Should().Be(2_000m); // never deducted
        f.Bus.OfType<TransactionFailedEvent>().Should().ContainSingle(e => e.Reason == TransactionFailedReason.GATEWAY_ERROR);
    }

    [Fact]
    public async Task F2_2E_GatewayTimeout_IsAGatewayError()
    {
        var (f, payer, source) = await PayerAsync();
        f.Gateway.Result = _ => throw new TimeoutException();
        var draft = await DraftAsync(f, payer, source, PaymentType.SEPA, 100m, bic: null);

        var result = await f.Payments.SubmitAsync(payer.UserId, payer.CustomerId, draft.Payment.Id, null);

        result.Payment.Status.Should().Be(PaymentStatus.FAILED);
        f.Bus.OfType<TransactionFailedEvent>().Should().ContainSingle(e => e.Reason == TransactionFailedReason.GATEWAY_ERROR);
    }

    [Fact]
    public void MockGateway_ErrorTriggerInPurpose_ReturnsError()
    {
        var gateway = new MockPaymentGateway();
        var message = new GatewayMessage(Guid.NewGuid(), PaymentType.SEPA, "LT", "X", GermanIban, null, 1m, "EUR", "test GATEWAY_ERROR");
        gateway.SendAsync(message).Result.Should().Be(GatewayResult.ERROR);
        gateway.SendAsync(message with { Purpose = "rent" }).Result.Should().Be(GatewayResult.CONFIRMED);
    }

    [Fact]
    public async Task PAY02_SepaToAnIbanOfThisBank_IsRejected()
    {
        var (f, payer, source) = await PayerAsync();
        var other = await f.AddAccountAsync(await f.AddCustomerAsync(), 0m);
        await FluentActions.Invoking(() => DraftAsync(f, payer, source, PaymentType.SEPA, 10m, iban: other.Iban, bic: null))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR");
    }

    // ------------------------------------------------------------------ incoming

    private static IncomingPayment Incoming(string iban, decimal amount = 50m, string currency = "EUR", string? id = "MSG-1") =>
        new(PaymentType.SEPA, iban, amount, currency, "Hans Müller", GermanIban, null, "Invoice", id);

    [Fact]
    public async Task PAY02_Incoming_CreditsAccountAndPublishesIncomingEvent()
    {
        var (f, payer, source) = await PayerAsync(balance: 0m);

        var result = await f.Incoming.ReceiveAsync(Incoming(source.Iban));

        result.Result.Should().Be("CREDITED");
        f.Db.Accounts.Single().Balance.Should().Be(50m);
        var tx = f.Db.Transactions.Single();
        tx.Amount.Should().Be(50m);
        tx.CounterpartyName.Should().Be("Hans Müller");
        tx.CounterpartyCountry.Should().Be("DE");
        f.Bus.OfType<TransactionCompletedEvent>().Should().ContainSingle(e =>
            e.Direction == TransactionDirection.INCOMING && e.UserId == payer.UserId);
    }

    [Fact]
    public async Task BR08_Incoming_IsAcceptedOnFrozenAccount()
    {
        var f = new TestFixture();
        var customer = await f.AddCustomerAsync();
        var account = await f.AddAccountAsync(customer, 0m, AccountStatus.FROZEN);

        (await f.Incoming.ReceiveAsync(Incoming(account.Iban))).Result.Should().Be("CREDITED");
    }

    [Fact]
    public async Task F2_Incoming_ClosedOrUnknownAccount_IsReturned()
    {
        var f = new TestFixture();
        var account = await f.AddAccountAsync(await f.AddCustomerAsync(), 0m, AccountStatus.CLOSED);

        (await f.Incoming.ReceiveAsync(Incoming(account.Iban))).Result.Should().Be("RETURNED");
        (await f.Incoming.ReceiveAsync(Incoming(GermanIban))).Result.Should().Be("RETURNED");
        f.Db.Transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task BR12_Incoming_RepeatedMessageId_IsCreditedOnce()
    {
        var (f, _, source) = await PayerAsync(balance: 0m);
        var first = await f.Incoming.ReceiveAsync(Incoming(source.Iban));
        var second = await f.Incoming.ReceiveAsync(Incoming(source.Iban));

        second.TransactionId.Should().Be(first.TransactionId!.Value);
        f.Db.Accounts.Single().Balance.Should().Be(50m);
    }
}

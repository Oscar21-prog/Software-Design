using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>Outgoing SEPA or SWIFT message formatted by the Payment Gateway Interface (§8.9).</summary>
public sealed record GatewayMessage(
    Guid TransactionId, PaymentType Type, string DebtorIban, string CreditorName, string CreditorIban,
    string? CreditorBic, decimal Amount, string Currency, string Purpose);

public enum GatewayResult { CONFIRMED, ERROR }

/// <summary>
/// Payment Gateway Interface towards the SEPA and SWIFT networks (§8.9). The networks are mocked (spec §1.4, DV-4).
/// </summary>
public interface IPaymentGateway
{
    Task<GatewayResult> SendAsync(GatewayMessage message, CancellationToken ct = default);
}

/// <summary>
/// Deterministic mock: every message is confirmed, except when the purpose contains "GATEWAY_ERROR", so that
/// alternative 2E (TRANSACTION_FAILED with reason GATEWAY_ERROR) can be shown and tested (proposal §4).
/// </summary>
public sealed class MockPaymentGateway : IPaymentGateway
{
    public const string ErrorTrigger = "GATEWAY_ERROR";

    public Task<GatewayResult> SendAsync(GatewayMessage message, CancellationToken ct = default) =>
        Task.FromResult(message.Purpose.Contains(ErrorTrigger, StringComparison.OrdinalIgnoreCase)
            ? GatewayResult.ERROR
            : GatewayResult.CONFIRMED);
}

/// <summary>Incoming SEPA or SWIFT message received from the gateway (F2, "Incoming payments").</summary>
public sealed record IncomingPayment(
    PaymentType Type, string TargetIban, decimal Amount, string Currency, string SenderName, string? SenderIban,
    string? SenderBic, string? Purpose, string? MessageId);

/// <summary>CREDITED with the new transaction, or RETURNED to the sender (unknown or CLOSED account).</summary>
public sealed record IncomingPaymentResult(string Result, Guid? TransactionId);

/// <summary>
/// F2 incoming payments: credited to the target IBAN if the account is OPEN or FROZEN (BR-08), as a COMPLETED credit
/// transaction with the sender's name, IBAN and country, and TRANSACTION_COMPLETED (direction INCOMING).
/// An amount in another currency is converted at the CBS rate without markup (decision D-019).
/// </summary>
public sealed class IncomingPaymentService(
    ICbsRepository repository, PricingService pricing, IEventBus eventBus, IClock clock)
{
    public async Task<IncomingPaymentResult> ReceiveAsync(IncomingPayment message, CancellationToken ct = default)
    {
        if (message.Type == PaymentType.INTERNAL)
            throw CbsErrors.Validation("Incoming gateway messages are SEPA or SWIFT.");
        Amounts.EnsureValid(message.Amount);
        var currency = Fields.Currency(message.Currency);
        if (message.Type == PaymentType.SEPA && currency != "EUR")
            throw CbsErrors.Validation("SEPA payments are in EUR only."); // BR-06
        var senderName = Fields.Name(message.SenderName);
        var senderIban = string.IsNullOrWhiteSpace(message.SenderIban) ? null : Fields.IbanOf(message.SenderIban);
        var senderBic = Fields.Bic(message.SenderBic, required: message.Type == PaymentType.SWIFT && senderIban is null);

        // BR-12: a repeated message id returns the first result.
        var key = string.IsNullOrWhiteSpace(message.MessageId) ? null : $"incoming:{message.MessageId.Trim()}";
        if (key is not null && await repository.GetTransactionByIdempotencyKeyAsync(key, ct) is { } previous)
            return new IncomingPaymentResult("CREDITED", previous.Id);

        var account = Iban.IsValid(message.TargetIban)
            ? await repository.GetAccountByIbanAsync(Iban.Normalize(message.TargetIban), ct)
            : null;
        if (account is null || account.Status == AccountStatus.CLOSED)
            return new IncomingPaymentResult("RETURNED", null); // returned to the sender

        var credited = await pricing.ConvertAsync(message.Amount, currency, account.Currency, ct);
        var now = clock.UtcNow;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Type = message.Type == PaymentType.SEPA ? TransactionType.SEPA : TransactionType.SWIFT,
            Status = TransactionStatus.COMPLETED,
            Amount = credited,
            Currency = account.Currency,
            CounterpartyName = senderName,
            CounterpartyIban = senderIban,
            // BR-11: country from the IBAN prefix, or BIC characters 5-6 if there is no IBAN.
            CounterpartyCountry = senderIban is not null ? Iban.CountryOf(senderIban) : senderBic?.Substring(4, 2),
            IdempotencyKey = key,
            CreatedAt = now,
            CompletedAt = now
        };
        account.Balance += credited;
        account.Version++;
        repository.Add(transaction);
        await repository.SaveChangesAsync(ct);

        var owner = await repository.GetCustomerReplicaAsync(account.CustomerId, ct);
        if (owner is not null)
        {
            await eventBus.PublishAsync("cbs", new TransactionCompletedEvent(
                owner.UserId, account.CustomerId, transaction.Id, account.Id, transaction.Type, message.Amount, currency,
                await pricing.ToEurAsync(message.Amount, currency, ct), TransactionDirection.INCOMING, senderName,
                transaction.CounterpartyCountry), ct);
        }
        return new IncomingPaymentResult("CREDITED", transaction.Id);
    }
}

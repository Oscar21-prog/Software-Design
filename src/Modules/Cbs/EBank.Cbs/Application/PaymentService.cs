using System.Globalization;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Internal;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Domain;
using EBank.Crm.Contracts;

namespace EBank.Cbs.Application;

public sealed record CreatePaymentCommand(
    Guid SourceAccountId,
    PaymentType Type,
    string BeneficiaryName,
    string BeneficiaryIban,
    string? BeneficiaryBic,
    decimal Amount,
    string Currency,
    string Purpose);

public sealed record PaymentView(Payment Payment, TransactionStatus? TransactionStatus);

/// <summary>
/// Payment engine, F2. This version covers PAY-01 (internal transfer): draft with quote, submit with SCA above
/// EUR 500 (BR-04), hold (BR-02, BR-03, BR-13), AML screening (BR-14) and settlement.
/// SEPA/SWIFT (PAY-02/03), dual signature (PAY-04) and FX (PAY-06) come in the next iterations.
/// </summary>
public sealed class PaymentService(
    ICbsRepository repository,
    BalanceService balances,
    ScaService sca,
    IAmlInternalApi aml,
    ICrmInternalApi crm,
    IEventBus eventBus,
    IClock clock)
{
    public const decimal ScaThresholdEur = 500m;      // BR-04
    public const decimal AmlFallbackLimitEur = 1000m; // BR-14
    public static readonly TimeSpan AmlTimeout = TimeSpan.FromSeconds(2);

    /// <summary>POST /api/v1/payments: creates a DRAFT with fee and FX quote (F2 step 1).</summary>
    public async Task<PaymentView> CreateDraftAsync(Guid userId, Guid customerId, CreatePaymentCommand cmd, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            throw CbsErrors.Validation("An Idempotency-Key header of at most 100 characters is required.");
        var previous = await repository.GetPaymentByIdempotencyKeyAsync(userId, idempotencyKey, ct);
        if (previous is not null) return await ViewAsync(previous, ct); // BR-12

        if (cmd.Type != PaymentType.INTERNAL)
            throw CbsErrors.Validation("Only INTERNAL payments are available in this version.");

        // BR-10
        Amounts.EnsureValid(cmd.Amount);
        var name = cmd.BeneficiaryName?.Trim() ?? string.Empty;
        var purpose = cmd.Purpose?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 70) throw CbsErrors.Validation("Beneficiary name must have 1-70 characters.");
        if (purpose.Length is < 1 or > 140) throw CbsErrors.Validation("Purpose must have 1-140 characters.");
        if (!Iban.IsValid(cmd.BeneficiaryIban)) throw CbsErrors.InvalidIban(); // BR-01
        var beneficiaryIban = Iban.Normalize(cmd.BeneficiaryIban);
        var currency = (cmd.Currency ?? string.Empty).Trim().ToUpperInvariant();

        CustomerRules.EnsureCanDebit(await repository.GetCustomerReplicaAsync(customerId, ct));
        var source = await repository.GetAccountAsync(cmd.SourceAccountId, ct);
        if (source is null || source.CustomerId != customerId) throw CbsErrors.AccountNotFound();
        if (source.Status != AccountStatus.OPEN) throw CbsErrors.AccountNotOpen();

        var target = await repository.GetAccountByIbanAsync(beneficiaryIban, ct);
        if (target is null || target.Status == AccountStatus.CLOSED)
            throw CbsErrors.AccountNotFound("Recipient account not found in this bank.");
        if (target.Id == source.Id) throw CbsErrors.Validation("Source and recipient accounts must be different.");
        if (currency != source.Currency || currency != target.Currency)
            throw CbsErrors.Validation("Payments between different currencies need exchange rates (PAY-06), not available yet.");

        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            CreatedById = userId,
            SourceAccountId = source.Id,
            Type = PaymentType.INTERNAL,
            BeneficiaryName = name,
            BeneficiaryIban = beneficiaryIban,
            BeneficiaryBic = cmd.BeneficiaryBic,
            Amount = cmd.Amount,
            Currency = currency,
            Purpose = purpose,
            Fee = 0m,                 // BR-05: internal EUR 0.00
            FxRate = null,            // same currency
            TotalDebit = cmd.Amount,
            AmountEur = Amounts.ToEur(cmd.Amount, currency),
            Status = PaymentStatus.DRAFT,
            IdempotencyKey = idempotencyKey,
            CreatedAt = clock.UtcNow
        };
        repository.Add(payment);
        await repository.SaveChangesAsync(ct);
        return new PaymentView(payment, null);
    }

    /// <summary>
    /// POST /api/v1/payments/{id}/submit (F2 steps 2-6). Above EUR 500 the X-SCA-Token (purpose PAYMENT,
    /// referenceId = payment id) is required. Repeating the call returns the current state.
    /// </summary>
    public async Task<PaymentView> SubmitAsync(Guid userId, Guid customerId, Guid paymentId, string? scaToken, CancellationToken ct = default)
    {
        var payment = await repository.GetPaymentAsync(paymentId, ct);
        if (payment is null || payment.CreatedById != userId) throw CbsErrors.AccountNotFound("Payment not found.");
        if (payment.Status != PaymentStatus.DRAFT || payment.TransactionId is not null)
            return await ViewAsync(payment, ct);

        var customer = CustomerRules.EnsureCanDebit(await repository.GetCustomerReplicaAsync(customerId, ct));
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct) ?? throw CbsErrors.AccountNotFound();
        if (source.Status != AccountStatus.OPEN) throw CbsErrors.AccountNotOpen();

        if (payment.AmountEur > ScaThresholdEur)
            await sca.ConsumeScaTokenAsync(scaToken, OtpPurpose.PAYMENT, payment.Id, userId, ct);

        // F2 step 2 / alternative 2A: no hold, Payment = FAILED.
        try
        {
            await balances.EnsureCanReserveAsync(source, payment.TotalDebit, payment.AmountEur, ct);
        }
        catch (EBankException ex) when (ex.Code is "INSUFFICIENT_FUNDS" or "DAILY_LIMIT_EXCEEDED")
        {
            payment.Status = PaymentStatus.FAILED;
            await repository.SaveChangesAsync(ct);
            throw;
        }

        var target = await repository.GetAccountByIbanAsync(payment.BeneficiaryIban, ct);
        var now = clock.UtcNow;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            AccountId = source.Id,
            Type = TransactionType.INTERNAL,
            Status = TransactionStatus.PENDING,
            Amount = -payment.Amount,
            Currency = payment.Currency,
            ToAccountId = target?.Id,
            PaymentId = payment.Id,
            CounterpartyName = payment.BeneficiaryName,
            CounterpartyIban = payment.BeneficiaryIban,
            CounterpartyCountry = Iban.CountryOf(payment.BeneficiaryIban),
            CreatedAt = now
        };
        var hold = new AccountHold
        {
            Id = Guid.NewGuid(),
            AccountId = source.Id,
            Amount = payment.TotalDebit,
            Currency = source.Currency,
            Status = HoldStatus.ACTIVE,
            ReferenceType = HoldReferenceType.PAYMENT,
            ReferenceId = payment.Id,
            TransactionId = transaction.Id,
            CreatedAt = now
        };
        repository.Add(transaction);
        repository.Add(hold);
        payment.TransactionId = transaction.Id;
        payment.HoldId = hold.Id;
        source.Version++;
        await repository.SaveChangesAsync(ct);

        // F2 step 4: AML screening (BR-14).
        var decision = await ScreenAsync(payment, transaction, customer, ct);
        if (decision == ScreeningOutcome.Hold)
        {
            transaction.Status = TransactionStatus.ON_HOLD; // alternative 2C / 2D: the hold stays ACTIVE
            await repository.SaveChangesAsync(ct);
            return new PaymentView(payment, transaction.Status);
        }

        await SettleAsync(payment, transaction, hold, ct);
        return new PaymentView(payment, transaction.Status);
    }

    /// <summary>F2 steps 5-6 for an internal transfer. Also used when AML publishes TRANSACTION_RELEASED.</summary>
    internal async Task SettleAsync(Payment payment, Transaction transaction, AccountHold hold, CancellationToken ct)
    {
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct) ?? throw CbsErrors.AccountNotFound();
        var target = transaction.ToAccountId is null ? null : await repository.GetAccountAsync(transaction.ToAccountId.Value, ct);
        var now = clock.UtcNow;

        if (target is null || target.Status == AccountStatus.CLOSED)
        {
            hold.Status = HoldStatus.RELEASED;
            transaction.Status = TransactionStatus.FAILED;
            payment.Status = PaymentStatus.FAILED;
            source.Version++;
            await repository.SaveChangesAsync(ct);
            return;
        }

        source.Balance -= payment.TotalDebit;
        source.Version++;
        target.Balance += payment.Amount; // FROZEN still accepts incoming funds (BR-08)
        target.Version++;
        hold.Status = HoldStatus.CONSUMED;
        transaction.Status = TransactionStatus.COMPLETED;
        transaction.CompletedAt = now;
        payment.Status = PaymentStatus.EXECUTED;
        payment.ExecutedAt = now;
        await repository.SaveChangesAsync(ct);

        // One TRANSACTION_COMPLETED per notified party (F2 step 6).
        var payer = await repository.GetCustomerReplicaAsync(source.CustomerId, ct);
        if (payer is not null)
        {
            await eventBus.PublishAsync("cbs", new TransactionCompletedEvent(
                payer.UserId, source.CustomerId, transaction.Id, source.Id, TransactionType.INTERNAL,
                payment.Amount, payment.Currency, payment.AmountEur, TransactionDirection.OUTGOING,
                payment.BeneficiaryName, Iban.CountryOf(payment.BeneficiaryIban)), ct);
        }

        var recipient = await repository.GetCustomerReplicaAsync(target.CustomerId, ct);
        if (recipient is not null)
        {
            var payerName = (await crm.GetCustomerByIdAsync(source.CustomerId, ct))?.DisplayName;
            await eventBus.PublishAsync("cbs", new TransactionCompletedEvent(
                recipient.UserId, target.CustomerId, transaction.Id, target.Id, TransactionType.INTERNAL,
                payment.Amount, payment.Currency, payment.AmountEur, TransactionDirection.INCOMING,
                payerName, Iban.CountryOf(source.Iban)), ct);
        }
    }

    /// <summary>AML answered TRANSACTION_REJECTED: Transaction = REJECTED, Payment = FAILED, hold RELEASED (2C).</summary>
    internal async Task RejectAsync(Payment payment, Transaction transaction, AccountHold hold, CancellationToken ct)
    {
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct) ?? throw CbsErrors.AccountNotFound();
        hold.Status = HoldStatus.RELEASED;
        transaction.Status = TransactionStatus.REJECTED;
        payment.Status = PaymentStatus.FAILED;
        source.Version++;
        await repository.SaveChangesAsync(ct);
        // No CBS event: the customer only gets AML's neutral message (AML-11).
    }

    private enum ScreeningOutcome { Allow, Hold }

    private async Task<ScreeningOutcome> ScreenAsync(Payment payment, Transaction transaction, CustomerReplica customer, CancellationToken ct)
    {
        var request = new ScreeningRequest(
            ReferenceId: transaction.Id,
            Source: ScreeningSource.PAYMENT,
            CustomerId: customer.CustomerId,
            AccountId: payment.SourceAccountId,
            InitiatedByUserId: payment.CreatedById,
            Direction: "OUTGOING",
            Amount: Money(payment.Amount),
            Currency: payment.Currency,
            AmountEur: Money(payment.AmountEur),
            CounterpartyName: payment.BeneficiaryName,
            CounterpartyIban: payment.BeneficiaryIban,
            CounterpartyCountry: Iban.CountryOf(payment.BeneficiaryIban),
            CreatedAt: transaction.CreatedAt);

        try
        {
            var response = await aml.ScreenAsync(request, ct).WaitAsync(AmlTimeout, ct);
            return response.Decision == ScreeningDecision.ALLOW ? ScreeningOutcome.Allow : ScreeningOutcome.Hold;
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is EBankException e && e.StatusCode >= 500))
        {
            // BR-14 / 2D: above EUR 1,000 the transaction is held (the retry scheduler comes later);
            // up to EUR 1,000 processing continues and AML checks it afterwards.
            return payment.AmountEur > AmlFallbackLimitEur ? ScreeningOutcome.Hold : ScreeningOutcome.Allow;
        }
    }

    private async Task<PaymentView> ViewAsync(Payment payment, CancellationToken ct)
    {
        TransactionStatus? status = null;
        if (payment.TransactionId is not null)
            status = (await repository.GetTransactionAsync(payment.TransactionId.Value, ct))?.Status;
        return new PaymentView(payment, status);
    }

    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}

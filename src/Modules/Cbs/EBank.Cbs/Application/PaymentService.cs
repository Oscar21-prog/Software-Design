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
    string Purpose,
    bool SaveBeneficiary = false);

public sealed record PaymentView(Payment Payment, TransactionStatus? TransactionStatus);

/// <summary>
/// Payment Processing Engine (§8.9). F2: draft with fee and FX quote (PAY-06), submit with SCA above EUR 500 (BR-04),
/// hold (BR-02, BR-03, BR-13), AML screening with retries (BR-14) and routing: internal (PAY-01) or through the payment
/// gateway for SEPA (PAY-02) and SWIFT (PAY-03). F3: dual-signature approval (PAY-04, BR-07).
/// </summary>
public sealed class PaymentService(
    ICbsRepository repository,
    BalanceService balances,
    PricingService pricing,
    AccessService access,
    ScaService sca,
    IAmlInternalApi aml,
    IPaymentGateway gateway,
    ICrmInternalApi crm,
    IEventBus eventBus,
    IClock clock)
{
    public const decimal ScaThresholdEur = 500m;      // BR-04
    public const decimal AmlFallbackLimitEur = 1000m; // BR-14
    public const int MaxAmlRetries = 5;               // BR-14
    public static readonly TimeSpan AmlTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan AmlRetryInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan GatewayTimeout = TimeSpan.FromSeconds(60); // F2 alternative 2E
    public static readonly TimeSpan ApprovalValidity = TimeSpan.FromDays(7);   // BR-07
    public const int MaxPageSize = 50;

    // ------------------------------------------------------------------ F2 step 1: draft with quote

    /// <summary>POST /api/v1/payments: creates a DRAFT with fee and FX quote (F2 step 1, PAY-06).</summary>
    public async Task<PaymentView> CreateDraftAsync(Guid userId, Guid customerId, CreatePaymentCommand cmd, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            throw CbsErrors.Validation("An Idempotency-Key header of at most 100 characters is required.");
        var previous = await repository.GetPaymentByIdempotencyKeyAsync(userId, idempotencyKey, ct);
        if (previous is not null) return await ViewAsync(previous, ct); // BR-12

        if (!Enum.IsDefined(cmd.Type)) throw CbsErrors.Validation("Payment type must be INTERNAL, SEPA or SWIFT.");

        // BR-10, BR-01, BR-06
        Amounts.EnsureValid(cmd.Amount);
        var name = Fields.Name(cmd.BeneficiaryName);
        var purpose = Fields.Purpose(cmd.Purpose);
        var beneficiaryIban = Fields.IbanOf(cmd.BeneficiaryIban);
        var bic = Fields.Bic(cmd.BeneficiaryBic, required: cmd.Type == PaymentType.SWIFT);
        var currency = Fields.Currency(cmd.Currency);
        if (cmd.Type == PaymentType.SEPA && currency != "EUR")
            throw CbsErrors.Validation("SEPA payments are in EUR only.");

        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var rights = await access.GetAsync(userId, customerId, cmd.SourceAccountId, ct);
        if (!rights.CanCreatePayments) throw CbsErrors.PermissionDenied();
        var source = rights.Account;
        CustomerRules.EnsureCanDebit(await repository.GetCustomerReplicaAsync(source.CustomerId, ct));
        if (source.Status != AccountStatus.OPEN) throw CbsErrors.AccountNotOpen();

        var target = await repository.GetAccountByIbanAsync(beneficiaryIban, ct);
        if (cmd.Type == PaymentType.INTERNAL)
        {
            if (target is null || target.Status == AccountStatus.CLOSED)
                throw CbsErrors.AccountNotFound("Recipient account not found in this bank.");
            if (target.Id == source.Id) throw CbsErrors.Validation("Source and recipient accounts must be different.");
            // The recipient is credited exactly the amount, in the recipient account's currency (decision D-018).
            if (currency != target.Currency)
                throw CbsErrors.Validation($"An internal transfer to this account must be in {target.Currency}.");
        }
        else if (target is not null)
        {
            // SEPA and SWIFT are for other banks; an IBAN of this bank is an internal transfer (decision D-018).
            throw CbsErrors.Validation("The recipient account is in this bank. Use an internal transfer.");
        }

        var quote = await pricing.QuoteAsync(cmd.Type, cmd.Amount, currency, source.Currency, ct);
        var payment = new Payment
        {
            Id = Guid.NewGuid(),
            CreatedById = userId,
            SourceAccountId = source.Id,
            Type = cmd.Type,
            BeneficiaryName = name,
            BeneficiaryIban = beneficiaryIban,
            BeneficiaryBic = bic,
            Amount = cmd.Amount,
            Currency = currency,
            Purpose = purpose,
            Fee = quote.Fee,
            FxRate = quote.FxRate,
            TotalDebit = quote.TotalDebit,
            AmountEur = quote.AmountEur,
            Status = PaymentStatus.DRAFT,
            IdempotencyKey = idempotencyKey,
            SaveBeneficiary = cmd.SaveBeneficiary,
            CreatedAt = clock.UtcNow
        };
        repository.Add(payment);
        await repository.SaveChangesAsync(ct);
        return new PaymentView(payment, null);
    }

    // ------------------------------------------------------------------ F2 steps 2-6 / F3 step 1: submit

    /// <summary>
    /// POST /api/v1/payments/{id}/submit. Normal accounts: F2 steps 2-6, above EUR 500 the X-SCA-Token (purpose
    /// PAYMENT, referenceId = payment id) is required. Dual-signature accounts: F3 step 1, no code, PENDING_APPROVAL.
    /// Repeating the call returns the current state.
    /// </summary>
    public async Task<PaymentView> SubmitAsync(Guid userId, Guid customerId, Guid paymentId, string? scaToken, CancellationToken ct = default)
    {
        var payment = await repository.GetPaymentAsync(paymentId, ct);
        if (payment is null || payment.CreatedById != userId) throw CbsErrors.AccountNotFound("Payment not found.");
        if (payment.Status != PaymentStatus.DRAFT || payment.HoldId is not null)
            return await ViewAsync(payment, ct);

        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        var rights = await access.GetAsync(userId, customerId, payment.SourceAccountId, ct);
        if (!rights.CanCreatePayments) throw CbsErrors.PermissionDenied();
        var source = rights.Account;
        CustomerRules.EnsureCanDebit(await repository.GetCustomerReplicaAsync(source.CustomerId, ct));
        if (source.Status != AccountStatus.OPEN) throw CbsErrors.AccountNotOpen();

        var settings = await repository.GetSettingsAsync(source.Id, ct);
        var dualSignature = settings?.DualSignatureRequired ?? false;

        // BR-04: SCA is done once, by the person who authorizes the payment (the Director in F3).
        if (!dualSignature && payment.AmountEur > ScaThresholdEur)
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

        var now = clock.UtcNow;
        var hold = new AccountHold
        {
            Id = Guid.NewGuid(),
            AccountId = source.Id,
            Amount = payment.TotalDebit,
            Currency = source.Currency,
            Status = HoldStatus.ACTIVE,
            ReferenceType = HoldReferenceType.PAYMENT,
            ReferenceId = payment.Id,
            TransactionId = Guid.NewGuid(), // the Transaction is created with this id at F2 step 4
            CreatedAt = now
        };
        repository.Add(hold);
        payment.HoldId = hold.Id;
        source.Version++;
        await SaveBeneficiaryAsync(payment, source.CustomerId, ct);

        if (dualSignature)
        {
            payment.Status = PaymentStatus.PENDING_APPROVAL;
            payment.ExpiresAt = now + ApprovalValidity;
            await repository.SaveChangesAsync(ct);

            foreach (var approver in (await repository.ListActiveMandatesAsync(source.Id, ct))
                     .Where(m => m.Has(MandatePermission.APPROVE_PAYMENTS)))
            {
                await eventBus.PublishAsync("cbs", new PaymentPendingApprovalEvent(
                    approver.UserId, payment.Id, source.Id, payment.Amount, payment.Currency, payment.BeneficiaryName), ct);
            }
            return new PaymentView(payment, null);
        }

        await repository.SaveChangesAsync(ct);
        return await ExecuteAsync(payment, hold, ct);
    }

    // ------------------------------------------------------------------ F3: approval, rejection, expiry

    /// <summary>
    /// F3 step 3 and alternative 3C: the approver needs APPROVE_PAYMENTS and must not be the creator. Called before the
    /// one-time code is created (POST /api/v1/sca/challenges with purpose PAYMENT_APPROVAL) and again on approval.
    /// </summary>
    public async Task<Payment> EnsureCanApproveAsync(Guid userId, Guid customerId, Guid paymentId, CancellationToken ct = default)
    {
        var payment = await repository.GetPaymentAsync(paymentId, ct) ?? throw CbsErrors.AccountNotFound("Payment not found.");
        var rights = await access.GetAsync(userId, customerId, payment.SourceAccountId, ct);
        if (!rights.CanApprovePayments) throw CbsErrors.PermissionDenied();
        if (payment.CreatedById == userId) throw CbsErrors.SameUserApproval();
        if (payment.Status != PaymentStatus.PENDING_APPROVAL)
            throw CbsErrors.InvalidState("The payment is not waiting for approval.");
        if (payment.ExpiresAt <= clock.UtcNow)
        {
            await ExpireAsync(payment, ct);
            throw CbsErrors.InvalidState("The payment has expired.");
        }
        return payment;
    }

    /// <summary>POST /api/v1/payments/{id}/approve (SCA, purpose PAYMENT_APPROVAL): F3 steps 3-4.</summary>
    public async Task<PaymentView> ApproveAsync(Guid userId, Guid customerId, Guid paymentId, string? scaToken, CancellationToken ct = default)
    {
        var payment = await EnsureCanApproveAsync(userId, customerId, paymentId, ct);
        // 3D: a wrong or expired code fails only the challenge; the payment stays PENDING_APPROVAL.
        await sca.ConsumeScaTokenAsync(scaToken, OtpPurpose.PAYMENT_APPROVAL, payment.Id, userId, ct);

        var hold = payment.HoldId is null ? null : await repository.GetHoldAsync(payment.HoldId.Value, ct);
        if (hold is null || hold.Status != HoldStatus.ACTIVE) throw CbsErrors.InvalidState("The payment has no active hold.");

        payment.Status = PaymentStatus.APPROVED;
        payment.ApprovedById = userId;
        Audit.Write(repository, clock, userId, "PAYMENT_APPROVED", payment.Id, nameof(PaymentStatus.PENDING_APPROVAL), nameof(PaymentStatus.APPROVED));
        await repository.SaveChangesAsync(ct);
        return await ExecuteAsync(payment, hold, ct); // F2 step 4, reusing the existing hold
    }

    /// <summary>POST /api/v1/payments/{id}/reject: F3 alternative 3A.</summary>
    public async Task<PaymentView> RejectAsync(Guid userId, Guid customerId, Guid paymentId, string? reason, CancellationToken ct = default)
    {
        var text = reason?.Trim() ?? string.Empty;
        if (text.Length is < 1 or > 500) throw CbsErrors.Validation("A reason of 1-500 characters is required.");

        var payment = await repository.GetPaymentAsync(paymentId, ct) ?? throw CbsErrors.AccountNotFound("Payment not found.");
        var rights = await access.GetAsync(userId, customerId, payment.SourceAccountId, ct);
        if (!rights.CanApprovePayments) throw CbsErrors.PermissionDenied();
        if (payment.Status != PaymentStatus.PENDING_APPROVAL)
            throw CbsErrors.InvalidState("The payment is not waiting for approval.");

        await ReleaseHoldAsync(payment, ct);
        payment.Status = PaymentStatus.REJECTED;
        payment.RejectionReason = text;
        Audit.Write(repository, clock, userId, "PAYMENT_REJECTED", payment.Id, nameof(PaymentStatus.PENDING_APPROVAL), $"{nameof(PaymentStatus.REJECTED)}: {text}");
        await repository.SaveChangesAsync(ct);

        await eventBus.PublishAsync("cbs", new PaymentRejectedEvent(payment.CreatedById, payment.Id, payment.Amount,
            payment.Currency, payment.BeneficiaryName, PaymentRejectedReason.REJECTED), ct);
        return new PaymentView(payment, null);
    }

    /// <summary>Scheduler: F3 alternative 3B, PENDING_APPROVAL older than 7 days becomes EXPIRED.</summary>
    public async Task<int> ExpirePendingApprovalsAsync(CancellationToken ct = default)
    {
        var expired = await repository.ListExpiredPendingApprovalsAsync(clock.UtcNow, ct);
        foreach (var payment in expired) await ExpireAsync(payment, ct);
        return expired.Count;
    }

    private async Task ExpireAsync(Payment payment, CancellationToken ct)
    {
        await ReleaseHoldAsync(payment, ct);
        payment.Status = PaymentStatus.EXPIRED;
        await repository.SaveChangesAsync(ct);
        await eventBus.PublishAsync("cbs", new PaymentRejectedEvent(payment.CreatedById, payment.Id, payment.Amount,
            payment.Currency, payment.BeneficiaryName, PaymentRejectedReason.EXPIRED), ct);
    }

    // ------------------------------------------------------------------ Lists

    /// <summary>GET /api/v1/payments: payments of the accounts the user can see, newest first.</summary>
    public async Task<(IReadOnlyList<PaymentView> Items, int Total)> ListAsync(Guid userId, Guid customerId,
        PaymentStatus? status, Guid? accountId, int page, int size, CancellationToken ct = default)
    {
        CustomerRules.EnsureCanUseBanking(await repository.GetCustomerReplicaAsync(customerId, ct));
        (page, size) = Paging.Normalize(page, size);
        var visible = (await access.ListAsync(userId, customerId, ct)).Select(a => a.Account.Id).ToList();
        if (accountId is not null)
        {
            if (!visible.Contains(accountId.Value)) throw CbsErrors.AccountNotFound();
            visible = [accountId.Value];
        }
        var (items, total) = await repository.ListPaymentsAsync(visible, status, (page - 1) * size, size, ct);
        var views = new List<PaymentView>();
        foreach (var p in items) views.Add(await ViewAsync(p, ct));
        return (views, total);
    }

    // ------------------------------------------------------------------ F2 steps 4-6

    /// <summary>F2 step 4: Transaction PENDING and AML screening, then routing (step 5) unless AML holds it.</summary>
    private async Task<PaymentView> ExecuteAsync(Payment payment, AccountHold hold, CancellationToken ct)
    {
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct) ?? throw CbsErrors.AccountNotFound();
        var now = clock.UtcNow;
        var transaction = new Transaction
        {
            Id = hold.TransactionId,
            AccountId = source.Id,
            Type = ToTransactionType(payment.Type),
            Status = TransactionStatus.PENDING,
            Amount = -(payment.TotalDebit - payment.Fee), // BR-11, in the account currency; the fee is on the payment
            Currency = source.Currency,
            ToAccountId = payment.Type == PaymentType.INTERNAL
                ? (await repository.GetAccountByIbanAsync(payment.BeneficiaryIban, ct))?.Id
                : null,
            PaymentId = payment.Id,
            CounterpartyName = payment.BeneficiaryName,
            CounterpartyIban = payment.BeneficiaryIban,
            CounterpartyCountry = Iban.CountryOf(payment.BeneficiaryIban),
            CreatedAt = now
        };
        repository.Add(transaction);
        payment.TransactionId = transaction.Id;
        await repository.SaveChangesAsync(ct);

        var decision = await ScreenAsync(payment, transaction, source.CustomerId, ct);
        if (decision == ScreeningOutcome.Allow)
        {
            await SettleAsync(payment, transaction, hold, ct);
            return new PaymentView(payment, transaction.Status);
        }

        // Alternatives 2C and 2D: ON_HOLD, the hold stays ACTIVE.
        transaction.Status = TransactionStatus.ON_HOLD;
        if (decision == ScreeningOutcome.Unavailable)
            payment.NextAmlRetryAt = clock.UtcNow + AmlRetryInterval;
        await repository.SaveChangesAsync(ct);
        return new PaymentView(payment, transaction.Status);
    }

    /// <summary>
    /// F2 steps 5-6: routes the payment (internal move, or SEPA/SWIFT through the gateway) and settles it.
    /// Also used when AML publishes TRANSACTION_RELEASED.
    /// </summary>
    internal async Task SettleAsync(Payment payment, Transaction transaction, AccountHold hold, CancellationToken ct)
    {
        payment.NextAmlRetryAt = null;
        if (payment.Type == PaymentType.INTERNAL)
        {
            await SettleInternalAsync(payment, transaction, hold, ct);
            return;
        }

        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct) ?? throw CbsErrors.AccountNotFound();
        GatewayResult result;
        try
        {
            result = await gateway.SendAsync(new GatewayMessage(transaction.Id, payment.Type, source.Iban,
                payment.BeneficiaryName, payment.BeneficiaryIban, payment.BeneficiaryBic, payment.Amount,
                payment.Currency, payment.Purpose), ct).WaitAsync(GatewayTimeout, ct);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is EBankException e && e.StatusCode >= 500))
        {
            result = GatewayResult.ERROR;
        }

        if (result != GatewayResult.CONFIRMED)
        {
            // Alternative 2E: the balance was never deducted.
            await FailAsync(payment, transaction, hold, TransactionFailedReason.GATEWAY_ERROR, ct);
            return;
        }

        var now = clock.UtcNow;
        source.Balance -= payment.TotalDebit;
        source.Version++;
        hold.Status = HoldStatus.CONSUMED;
        transaction.Status = TransactionStatus.COMPLETED;
        transaction.CompletedAt = now;
        payment.Status = PaymentStatus.EXECUTED;
        payment.ExecutedAt = now;
        await repository.SaveChangesAsync(ct);

        var payer = await repository.GetCustomerReplicaAsync(source.CustomerId, ct);
        if (payer is not null)
        {
            await eventBus.PublishAsync("cbs", new TransactionCompletedEvent(
                payer.UserId, source.CustomerId, transaction.Id, source.Id, transaction.Type, payment.Amount,
                payment.Currency, payment.AmountEur, TransactionDirection.OUTGOING, payment.BeneficiaryName,
                transaction.CounterpartyCountry), ct);
        }
    }

    private async Task SettleInternalAsync(Payment payment, Transaction transaction, AccountHold hold, CancellationToken ct)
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
    internal async Task AmlRejectAsync(Payment payment, Transaction transaction, AccountHold hold, CancellationToken ct)
    {
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct) ?? throw CbsErrors.AccountNotFound();
        hold.Status = HoldStatus.RELEASED;
        transaction.Status = TransactionStatus.REJECTED;
        payment.Status = PaymentStatus.FAILED;
        payment.NextAmlRetryAt = null;
        source.Version++;
        await repository.SaveChangesAsync(ct);
        // No CBS event: the customer only gets AML's neutral message (AML-11).
    }

    private async Task FailAsync(Payment payment, Transaction transaction, AccountHold hold, TransactionFailedReason reason, CancellationToken ct)
    {
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct) ?? throw CbsErrors.AccountNotFound();
        hold.Status = HoldStatus.RELEASED;
        transaction.Status = TransactionStatus.FAILED;
        payment.Status = PaymentStatus.FAILED;
        source.Version++;
        await repository.SaveChangesAsync(ct);
        await eventBus.PublishAsync("cbs", new TransactionFailedEvent(payment.CreatedById, payment.Id, transaction.Id,
            payment.Amount, payment.Currency, payment.BeneficiaryName, reason), ct);
    }

    private async Task ReleaseHoldAsync(Payment payment, CancellationToken ct)
    {
        if (payment.HoldId is null) return;
        var hold = await repository.GetHoldAsync(payment.HoldId.Value, ct);
        if (hold is null || hold.Status != HoldStatus.ACTIVE) return;
        hold.Status = HoldStatus.RELEASED;
        var source = await repository.GetAccountAsync(payment.SourceAccountId, ct);
        if (source is not null) source.Version++;
    }

    // ------------------------------------------------------------------ AML (BR-14)

    private enum ScreeningOutcome { Allow, Hold, Unavailable }

    private async Task<ScreeningOutcome> ScreenAsync(Payment payment, Transaction transaction, Guid customerId, CancellationToken ct)
    {
        var request = new ScreeningRequest(
            ReferenceId: transaction.Id, // a repeated call uses the same referenceId, so AML returns the first decision
            Source: ScreeningSource.PAYMENT,
            CustomerId: customerId,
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
            // BR-14 / 2D: above EUR 1,000 the transaction is held and the call repeated; up to EUR 1,000 processing
            // continues and AML checks it afterwards.
            return payment.AmountEur > AmlFallbackLimitEur ? ScreeningOutcome.Unavailable : ScreeningOutcome.Allow;
        }
    }

    /// <summary>
    /// Scheduler (BR-14): repeats the AML call every minute for ON_HOLD transactions that AML did not answer, at most
    /// 5 times. After the fifth failure CBS publishes AML_SCREENING_FAILED and the transaction stays ON_HOLD.
    /// </summary>
    public async Task<int> RetryAmlScreeningsAsync(CancellationToken ct = default)
    {
        var due = await repository.ListDueAmlRetriesAsync(clock.UtcNow, ct);
        foreach (var payment in due)
        {
            var transaction = payment.TransactionId is null ? null : await repository.GetTransactionAsync(payment.TransactionId.Value, ct);
            var hold = payment.HoldId is null ? null : await repository.GetHoldAsync(payment.HoldId.Value, ct);
            var source = await repository.GetAccountAsync(payment.SourceAccountId, ct);
            if (transaction is null || hold is null || source is null || transaction.Status != TransactionStatus.ON_HOLD)
            {
                payment.NextAmlRetryAt = null;
                await repository.SaveChangesAsync(ct);
                continue;
            }

            payment.AmlRetryCount++;
            var decision = await ScreenAsync(payment, transaction, source.CustomerId, ct);
            if (decision == ScreeningOutcome.Allow)
            {
                await SettleAsync(payment, transaction, hold, ct);
                continue;
            }
            if (decision == ScreeningOutcome.Hold)
            {
                payment.NextAmlRetryAt = null; // AML answered HOLD: the AML officer decides (2C)
                await repository.SaveChangesAsync(ct);
                continue;
            }

            if (payment.AmlRetryCount >= MaxAmlRetries)
            {
                payment.NextAmlRetryAt = null;
                await repository.SaveChangesAsync(ct);
                await eventBus.PublishAsync("cbs", new AmlScreeningFailedEvent(transaction.Id, source.CustomerId), ct);
            }
            else
            {
                payment.NextAmlRetryAt = clock.UtcNow + AmlRetryInterval;
                await repository.SaveChangesAsync(ct);
            }
        }
        return due.Count;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>W-CBS-05 "Save recipient": the Beneficiary is created when the payment is submitted (PAY-05).</summary>
    private async Task SaveBeneficiaryAsync(Payment payment, Guid ownerCustomerId, CancellationToken ct)
    {
        if (!payment.SaveBeneficiary) return;
        if (await repository.GetBeneficiaryByIbanAsync(ownerCustomerId, payment.BeneficiaryIban, ct) is not null) return;
        repository.Add(new Beneficiary
        {
            Id = Guid.NewGuid(), CustomerId = ownerCustomerId, Name = payment.BeneficiaryName,
            Iban = payment.BeneficiaryIban, SwiftBic = payment.BeneficiaryBic, CreatedAt = clock.UtcNow
        });
    }

    private static TransactionType ToTransactionType(PaymentType type) => type switch
    {
        PaymentType.SEPA => TransactionType.SEPA,
        PaymentType.SWIFT => TransactionType.SWIFT,
        _ => TransactionType.INTERNAL
    };

    private async Task<PaymentView> ViewAsync(Payment payment, CancellationToken ct)
    {
        TransactionStatus? status = null;
        if (payment.TransactionId is not null)
            status = (await repository.GetTransactionAsync(payment.TransactionId.Value, ct))?.Status;
        return new PaymentView(payment, status);
    }

    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
}

internal static class Paging
{
    /// <summary>§3.2 / NFR: server-side paging, 50 rows by default and at most 50.</summary>
    public static (int Page, int Size) Normalize(int page, int size) =>
        (page < 1 ? 1 : page, size is < 1 or > PaymentService.MaxPageSize ? PaymentService.MaxPageSize : size);
}

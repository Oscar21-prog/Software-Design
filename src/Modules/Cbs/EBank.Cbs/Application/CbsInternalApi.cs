using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Cbs.Contracts.Internal;
using EBank.Cbs.Domain;

namespace EBank.Cbs.Application;

/// <summary>
/// Implementation of the /internal/cbs/... contract (spec §8.10.2). Holds and postings are CBS-04 / F4.
/// Preconditions of F4: the account is OPEN (credits also accept FROZEN, BR-08) and the customer is not RESTRICTED.
/// </summary>
public sealed class CbsInternalApi(
    ICbsRepository repository,
    BalanceService balances,
    PricingService pricing,
    ScaService sca,
    IEventBus eventBus,
    IClock clock) : ICbsInternalApi
{
    public async Task<InternalAccountResponse?> GetAccountAsync(Guid accountId, CancellationToken ct = default)
    {
        var account = await repository.GetAccountAsync(accountId, ct);
        if (account is null) return null;
        return new InternalAccountResponse(account.Id, account.CustomerId, account.Currency, account.Status,
            account.Balance, await balances.GetAvailableBalanceAsync(account, ct));
    }

    public async Task<AccountByIbanResponse?> GetAccountByIbanAsync(string iban, CancellationToken ct = default)
    {
        var account = await repository.GetAccountByIbanAsync(Iban.Normalize(iban), ct);
        return account is null ? null : new AccountByIbanResponse(account.Id, account.CustomerId, account.Status);
    }

    public async Task<IReadOnlyList<CustomerAccountResponse>> GetCustomerAccountsAsync(Guid customerId, CancellationToken ct = default)
    {
        var result = new List<CustomerAccountResponse>();
        foreach (var a in await repository.ListAccountsByCustomerAsync(customerId, ct))
            result.Add(new CustomerAccountResponse(a.Id, a.Iban, a.Type, a.Currency, a.Status, a.Balance,
                await balances.GetAvailableBalanceAsync(a, ct)));
        return result;
    }

    public async Task<ValidateScaTokenResponse> ValidateScaTokenAsync(ValidateScaTokenRequest request, CancellationToken ct = default)
    {
        await sca.ConsumeScaTokenAsync(request.ScaToken, request.Purpose, request.ReferenceId, null, ct);
        return new ValidateScaTokenResponse(true);
    }

    public async Task<CreateHoldResponse> CreateHoldAsync(CreateHoldRequest request, string idempotencyKey, CancellationToken ct = default)
    {
        EnsureIdempotencyKey(idempotencyKey);
        var previous = await repository.GetTransactionByIdempotencyKeyAsync(idempotencyKey, ct);
        if (previous is not null)
        {
            var previousHold = await repository.GetHoldByTransactionIdAsync(previous.Id, ct);
            if (previousHold is not null) return new CreateHoldResponse(previousHold.Id, previous.Id);
            throw CbsErrors.Validation("The Idempotency-Key was already used for another operation.");
        }

        if (request.ReferenceType != HoldReferenceType.CARD_AUTHORIZATION)
            throw CbsErrors.Validation("Only CARD_AUTHORIZATION holds can be created through this interface.");
        Amounts.EnsureValid(request.Amount);

        var account = await GetDebitableAccountAsync(request.AccountId, request.Currency, ct);
        await balances.EnsureCanReserveAsync(account, request.Amount, await pricing.ToEurAsync(request.Amount, account.Currency, ct), ct);

        var now = clock.UtcNow;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Type = TransactionType.CARD,
            Status = TransactionStatus.PENDING,
            Amount = -request.Amount,
            Currency = account.Currency,
            ReferenceId = request.ReferenceId,
            IdempotencyKey = idempotencyKey,
            CreatedAt = now
        };
        var hold = new AccountHold
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Amount = request.Amount,
            Currency = account.Currency,
            Status = HoldStatus.ACTIVE,
            ReferenceType = request.ReferenceType,
            ReferenceId = request.ReferenceId,
            TransactionId = transaction.Id,
            ExpiresAt = request.ExpiresAt,
            CreatedAt = now
        };
        repository.Add(transaction);
        repository.Add(hold);
        account.Version++; // two concurrent holds on one account conflict instead of overspending
        await repository.SaveChangesAsync(ct);
        return new CreateHoldResponse(hold.Id, transaction.Id);
    }

    public async Task<TransactionResponse> CaptureHoldAsync(Guid holdId, CaptureHoldRequest request, CancellationToken ct = default)
    {
        var hold = await repository.GetHoldAsync(holdId, ct) ?? throw CbsErrors.InvalidState("Hold not found.");
        var transaction = await repository.GetTransactionAsync(hold.TransactionId, ct)
                          ?? throw CbsErrors.InvalidState("Hold transaction not found.");
        if (hold.Status == HoldStatus.CONSUMED) return ToResponse(transaction, null); // repeated capture
        if (hold.Status != HoldStatus.ACTIVE) throw CbsErrors.InvalidState("The hold is not active.");

        var finalAmount = request.FinalAmount ?? hold.Amount;
        Amounts.EnsureValid(finalAmount);
        if (finalAmount > hold.Amount)
            throw CbsErrors.Validation("The final amount cannot be above the reserved amount.");

        var account = await repository.GetAccountAsync(hold.AccountId, ct) ?? throw CbsErrors.AccountNotFound();
        account.Balance -= finalAmount; // BR-13: the balance is deducted only when the hold is consumed
        account.Version++;
        hold.Status = HoldStatus.CONSUMED;
        transaction.Amount = -finalAmount;
        transaction.Status = TransactionStatus.COMPLETED;
        transaction.CompletedAt = clock.UtcNow;
        await repository.SaveChangesAsync(ct);
        return ToResponse(transaction, null); // F4: no TRANSACTION_COMPLETED for card transactions
    }

    public async Task CancelHoldAsync(Guid holdId, CancellationToken ct = default)
    {
        var hold = await repository.GetHoldAsync(holdId, ct) ?? throw CbsErrors.InvalidState("Hold not found.");
        if (hold.Status == HoldStatus.RELEASED) return; // repeated cancel
        if (hold.Status != HoldStatus.ACTIVE) throw CbsErrors.InvalidState("The hold is not active.");

        var account = await repository.GetAccountAsync(hold.AccountId, ct) ?? throw CbsErrors.AccountNotFound();
        var transaction = await repository.GetTransactionAsync(hold.TransactionId, ct);
        hold.Status = HoldStatus.RELEASED;
        if (transaction is not null) transaction.Status = TransactionStatus.FAILED;
        account.Version++;
        await repository.SaveChangesAsync(ct);
    }

    /// <summary>Scheduler (§8.9): card holds past expiresAt are RELEASED and their transaction FAILED (F4 alternative 4B).</summary>
    public async Task<int> ExpireCardHoldsAsync(CancellationToken ct = default)
    {
        var expired = await repository.ListExpiredCardHoldsAsync(clock.UtcNow, ct);
        foreach (var hold in expired)
        {
            hold.Status = HoldStatus.RELEASED;
            var transaction = await repository.GetTransactionAsync(hold.TransactionId, ct);
            if (transaction is not null && transaction.Status == TransactionStatus.PENDING) transaction.Status = TransactionStatus.FAILED;
            var account = await repository.GetAccountAsync(hold.AccountId, ct);
            if (account is not null) account.Version++;
            await repository.SaveChangesAsync(ct);
        }
        return expired.Count;
    }

    public async Task<TransactionResponse> CreditPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default)
    {
        if (request.Type != TransactionType.LOAN)
            throw CbsErrors.Validation("A credit posting must have type LOAN.");
        return await PostAsync(request, idempotencyKey, isCredit: true, ct);
    }

    public async Task<TransactionResponse> DebitPostingAsync(PostingRequest request, string idempotencyKey, CancellationToken ct = default)
    {
        if (request.Type is not (TransactionType.LOAN or TransactionType.CARD_REPAYMENT))
            throw CbsErrors.Validation("A debit posting must have type LOAN or CARD_REPAYMENT.");
        return await PostAsync(request, idempotencyKey, isCredit: false, ct);
    }

    public async Task<IReadOnlyList<TransactionResponse>> GetTransactionsAsync(TransactionQuery query, CancellationToken ct = default)
    {
        if (query.To <= query.From) throw CbsErrors.Validation("'to' must be after 'from'.");
        var rows = await repository.ListByCompletedAtAsync(query.From, query.To, query.Status, ct);
        return rows.Select(r => ToResponse(r.Transaction, r.Payment)).ToList();
    }

    private async Task<TransactionResponse> PostAsync(PostingRequest request, string idempotencyKey, bool isCredit, CancellationToken ct)
    {
        EnsureIdempotencyKey(idempotencyKey);
        var previous = await repository.GetTransactionByIdempotencyKeyAsync(idempotencyKey, ct);
        if (previous is not null) return ToResponse(previous, null); // BR-12

        Amounts.EnsureValid(request.Amount);
        var account = await repository.GetAccountAsync(request.AccountId, ct) ?? throw CbsErrors.AccountNotFound();
        if (!string.Equals(account.Currency, request.Currency, StringComparison.OrdinalIgnoreCase))
            throw CbsErrors.Validation("The currency does not match the account currency.");

        if (isCredit)
        {
            if (account.Status == AccountStatus.CLOSED) throw CbsErrors.AccountNotOpen(); // F4 alternative 4C
        }
        else if (account.Status != AccountStatus.OPEN)
        {
            throw CbsErrors.AccountNotOpen();
        }

        var customer = CustomerRules.EnsureCanDebit(await repository.GetCustomerReplicaAsync(account.CustomerId, ct));
        var amountEur = await pricing.ToEurAsync(request.Amount, account.Currency, ct);

        if (!isCredit && await balances.GetAvailableBalanceAsync(account, ct) < request.Amount)
            throw CbsErrors.InsufficientFunds(); // F4 alternative 4A: nothing is created

        var now = clock.UtcNow;
        var transaction = new Transaction
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            Type = request.Type,
            Status = TransactionStatus.COMPLETED,
            Amount = isCredit ? request.Amount : -request.Amount,
            Currency = account.Currency,
            ReferenceId = request.ReferenceId,
            IdempotencyKey = idempotencyKey,
            CreatedAt = now,
            CompletedAt = now
        };
        account.Balance += transaction.Amount;
        account.Version++;
        repository.Add(transaction);
        await repository.SaveChangesAsync(ct);

        // §8.10.3: TRANSACTION_COMPLETED for LOAN; not for CARD_REPAYMENT.
        if (request.Type == TransactionType.LOAN)
        {
            await eventBus.PublishAsync("cbs", new TransactionCompletedEvent(
                customer.UserId, account.CustomerId, transaction.Id, account.Id, TransactionType.LOAN,
                request.Amount, account.Currency, amountEur,
                isCredit ? TransactionDirection.INCOMING : TransactionDirection.OUTGOING,
                null, null), ct);
        }
        return ToResponse(transaction, null);
    }

    private async Task<Account> GetDebitableAccountAsync(Guid accountId, string currency, CancellationToken ct)
    {
        var account = await repository.GetAccountAsync(accountId, ct) ?? throw CbsErrors.AccountNotFound();
        if (!string.Equals(account.Currency, currency, StringComparison.OrdinalIgnoreCase))
            throw CbsErrors.Validation("The currency does not match the account currency.");
        if (account.Status != AccountStatus.OPEN) throw CbsErrors.AccountNotOpen();
        CustomerRules.EnsureCanDebit(await repository.GetCustomerReplicaAsync(account.CustomerId, ct));
        return account;
    }

    private static void EnsureIdempotencyKey(string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            throw CbsErrors.Validation("An Idempotency-Key of at most 100 characters is required.");
    }

    internal static TransactionResponse ToResponse(Transaction t, Payment? p) => new(
        t.Id, t.AccountId, t.Type, t.Status, t.Amount, t.Currency, t.ToAccountId, t.PaymentId, t.ReferenceId,
        t.CounterpartyName, t.CounterpartyIban, t.CounterpartyCountry, t.CreatedAt, t.CompletedAt,
        p?.Fee, p?.FxRate);
}

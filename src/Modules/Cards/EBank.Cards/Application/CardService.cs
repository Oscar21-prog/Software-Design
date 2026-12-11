using EBank.BuildingBlocks.Time;
using EBank.Cards.Contracts.Enums;
using EBank.Cards.Domain;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Internal;
using EBank.Crm.Contracts;
using EBank.Crm.Contracts.Enums;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Internal;
using EBank.Loans.Contracts.Enums;
using EBank.Loans.Contracts.Internal;
using EBank.BuildingBlocks.Events;
using EBank.Cards.Contracts.Events;

namespace EBank.Cards.Application;

public sealed class CardService(
    ICardsRepository repository,
    ICrmInternalApi crm,
    ICbsInternalApi cbs,
    CardPanGenerator panGenerator,
    IClock clock,
    IEventBus eventBus,
    IAmlInternalApi? aml = null,
    ILoansInternalApi? loans = null)
{
    public async Task<CardOrderView> OrderDebitCardAsync(
        Guid customerId,
        string? idempotencyKey,
        Guid accountId,
        Guid? replacesCardId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw CardsErrors.Validation("The Idempotency-Key header is required.");
        if (idempotencyKey.Length > 200)
            throw CardsErrors.Validation("The Idempotency-Key header cannot exceed 200 characters.");

        var existingOrder = await repository.GetOrderByIdempotencyKeyAsync(customerId, idempotencyKey, ct);
        if (existingOrder is not null)
            return new CardOrderView(existingOrder.Id, existingOrder.CardId, existingOrder.Status, existingOrder.CreatedAt);

        var customer = await crm.GetCustomerByIdAsync(customerId, ct)
            ?? throw CardsErrors.CustomerNotEligible();
        if (customer.Status != CustomerStatus.ACTIVE)
            throw CardsErrors.CustomerNotEligible();

        var account = await cbs.GetAccountAsync(accountId, ct)
            ?? throw CardsErrors.AccountNotFound();
        if (account.CustomerId != customerId)
            throw CardsErrors.AccountNotOpen();
        if (account.Status != AccountStatus.OPEN || account.Currency != "EUR")
            throw CardsErrors.AccountNotOpen();

        var now = clock.UtcNow;
        Card? replacement = null;
        if (replacesCardId is not null)
        {
            replacement = await repository.GetCardAsync(customerId, replacesCardId.Value, ct)
                ?? throw CardsErrors.CardNotFound();
            if (replacement.Type != CardType.DEBIT)
                throw CardsErrors.InvalidState();
            if (replacement.Status is not (CardStatus.PERM_BLOCKED or CardStatus.EXPIRED))
                throw CardsErrors.InvalidState();
            if (replacement.AccountId != accountId)
                throw CardsErrors.AccountNotOpen();
        }
        var issuedMonth = new DateOnly(now.Year, now.Month, 1).AddMonths(36);
        var card = new Card
        {
            CustomerId = customerId,
            AccountId = accountId,
            Type = CardType.DEBIT,
            Status = CardStatus.INACTIVE,
            IssuedAt = now,
            ExpiresAt = issuedMonth.AddMonths(1).AddDays(-1),
            ReplacesCardId = replacement?.Id
        };
        var pan = panGenerator.Generate();
        card.PanEncrypted = pan.EncryptedPan;
        card.PanHash = pan.PanHash;
        card.Last4 = pan.Last4;

        var limit = new CardLimit
        {
            CardId = card.Id,
            PerTransactionAmount = 500m,
            DailyAmount = 1500m
        };
        card.Limit = limit;
        var order = new CardOrder
        {
            CustomerId = customerId,
            CardId = card.Id,
            IdempotencyKey = idempotencyKey,
            Status = CardOrderStatus.ISSUED,
            CreatedAt = now
        };

        repository.Add(card, limit, order);
        await repository.SaveChangesAsync(ct);
        return new CardOrderView(order.Id, card.Id, order.Status, order.CreatedAt);
    }

    public async Task<IReadOnlyList<CardView>> ListCardsAsync(Guid customerId, CancellationToken ct = default)
    {
        var cards = await repository.ListCardsAsync(customerId, ct);
        return cards.Select(CardView.From).ToArray();
    }

    public async Task<CardDetailsView> GetCardAsync(Guid customerId, Guid cardId, CancellationToken ct = default)
    {
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        return CardDetailsView.From(card);
    }

    public async Task<CardView> ActivateAsync(
        Guid customerId,
        Guid cardId,
        string? scaToken,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(scaToken))
            throw CardsErrors.ScaCodeInvalid();

        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (card.Status != CardStatus.INACTIVE)
            throw CardsErrors.InvalidState();
        var customer = await crm.GetCustomerByIdAsync(customerId, ct)
            ?? throw CardsErrors.CustomerNotEligible();
        if (customer.Status != CustomerStatus.ACTIVE)
            throw CardsErrors.CustomerNotEligible();

        var validation = await cbs.ValidateScaTokenAsync(
            new ValidateScaTokenRequest(scaToken, OtpPurpose.CARD_ACTIVATION, cardId), ct);
        if (!validation.Valid)
            throw CardsErrors.ScaCodeInvalid();

        card.Status = CardStatus.ACTIVE;
        await repository.SaveChangesAsync(ct);
        return CardView.From(card);
    }

    public async Task<CardLimitView> UpdateLimitsAsync(
        Guid customerId,
        Guid cardId,
        decimal perTransactionAmount,
        decimal dailyAmount,
        CancellationToken ct = default)
    {
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (card.Status is CardStatus.PERM_BLOCKED or CardStatus.CANCELLED or CardStatus.EXPIRED)
            throw CardsErrors.InvalidState();
        var limit = card.Limit ?? throw CardsErrors.CardLimitMissing();
        if (perTransactionAmount < 0m || dailyAmount < 0m
            || perTransactionAmount > 5000m || dailyAmount > 10_000m
            || perTransactionAmount > dailyAmount)
            throw CardsErrors.Validation("Card limit exceeds the bank maximum or is inconsistent.");
        limit.PerTransactionAmount = perTransactionAmount;
        limit.DailyAmount = dailyAmount;
        await repository.SaveChangesAsync(ct);
        return new CardLimitView(
            limit.CardId,
            limit.PerTransactionAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            limit.DailyAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
    }

    public async Task<CardView> BlockAsync(Guid customerId, Guid cardId, CancellationToken ct = default)
    {
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (card.Status == CardStatus.TEMP_BLOCKED)
            return CardView.From(card);
        if (card.Status != CardStatus.ACTIVE)
            throw CardsErrors.InvalidState();
        card.Status = CardStatus.TEMP_BLOCKED;
        await repository.SaveChangesAsync(ct);
        await eventBus.PublishAsync("Cards", new CardBlockedEvent(
            customerId, customerId, card.Id, card.Last4), ct);
        return CardView.From(card);
    }

    public async Task<CardView> UnblockAsync(Guid customerId, Guid cardId, CancellationToken ct = default)
    {
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (card.Status != CardStatus.TEMP_BLOCKED)
            throw CardsErrors.InvalidState();
        var customer = await crm.GetCustomerByIdAsync(customerId, ct);
        if (customer?.Status != CustomerStatus.ACTIVE)
            throw CardsErrors.CustomerNotEligible();
        if (card.Type == CardType.DEBIT)
        {
            var account = await cbs.GetAccountAsync(card.AccountId, ct);
            if (account is null || account.CustomerId != customerId
                || account.Status != AccountStatus.OPEN || account.Currency != "EUR")
                throw CardsErrors.AccountNotOpen();
        }
        card.Status = CardStatus.ACTIVE;
        await repository.SaveChangesAsync(ct);
        return CardView.From(card);
    }

    public async Task<CardView> ReportLostAsync(Guid customerId, Guid cardId, CancellationToken ct = default)
    {
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (card.Status == CardStatus.PERM_BLOCKED)
            return CardView.From(card);
        card.Status = CardStatus.PERM_BLOCKED;
        await repository.SaveChangesAsync(ct);
        await eventBus.PublishAsync("Cards", new CardBlockedEvent(
            customerId, customerId, card.Id, card.Last4), ct);
        return CardView.From(card);
    }

    public async Task<CardOrderView> OrderCreditCardAsync(
        Guid customerId,
        string? idempotencyKey,
        decimal requestedLimit,
        Guid? replacesCardId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw CardsErrors.Validation("The Idempotency-Key header is required.");
        var existing = await repository.GetOrderByIdempotencyKeyAsync(customerId, idempotencyKey, ct);
        if (existing is not null)
            return new CardOrderView(existing.Id, existing.CardId, existing.Status, existing.CreatedAt);

        var customer = await crm.GetCustomerByIdAsync(customerId, ct);
        if (customer?.Status != CustomerStatus.ACTIVE)
            throw CardsErrors.CustomerNotEligible();

        Card? replacement = null;
        if (replacesCardId is not null)
        {
            replacement = await repository.GetCardAsync(customerId, replacesCardId.Value, ct)
                ?? throw CardsErrors.CardNotFound();
            if (replacement.Type != CardType.CREDIT)
                throw CardsErrors.InvalidState();
            if (replacement.Status is not (CardStatus.PERM_BLOCKED or CardStatus.EXPIRED))
                throw CardsErrors.InvalidState();
        }

        CreditCardAssessmentResponse assessment;
        if (replacement is not null)
        {
            assessment = new CreditCardAssessmentResponse(
                CreditAssessmentDecision.APPROVED,
                (replacement.CreditLimit ?? 0m).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            if (requestedLimit < 100m || requestedLimit > 10_000m)
                throw CardsErrors.CreditLimitOutOfRange();
            if (loans is null)
                throw CardsErrors.ServiceUnavailable();
            try
            {
                assessment = await loans.AssessCreditCardAsync(
                    new CreditCardAssessmentRequest(customerId, requestedLimit.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)),
                    ct);
            }
            catch (Exception)
            {
                var failedOrder = new CardOrder
                {
                    CustomerId = customerId,
                    IdempotencyKey = idempotencyKey,
                    Status = CardOrderStatus.FAILED,
                    CreatedAt = clock.UtcNow
                };
                repository.Add(failedOrder);
                await repository.SaveChangesAsync(ct);
                throw CardsErrors.ServiceUnavailable();
            }
        }
        if (assessment.Decision != CreditAssessmentDecision.APPROVED)
        {
            var rejectedOrder = new CardOrder
            {
                CustomerId = customerId,
                IdempotencyKey = idempotencyKey,
                Status = CardOrderStatus.REJECTED,
                CreatedAt = clock.UtcNow
            };
            repository.Add(rejectedOrder);
            await repository.SaveChangesAsync(ct);
            return new CardOrderView(rejectedOrder.Id, rejectedOrder.CardId, rejectedOrder.Status, rejectedOrder.CreatedAt);
        }

        var now = clock.UtcNow;
        var card = new Card
        {
            CustomerId = customerId,
            Type = CardType.CREDIT,
            Status = CardStatus.INACTIVE,
            IssuedAt = now,
            ExpiresAt = new DateOnly(now.Year, now.Month, 1).AddMonths(36).AddMonths(1).AddDays(-1),
            ReplacesCardId = replacement?.Id,
            CreditLimit = decimal.Parse(assessment.CreditLimit, System.Globalization.CultureInfo.InvariantCulture),
            OutstandingAmount = replacement?.OutstandingAmount ?? 0m,
            PendingAmount = replacement?.PendingAmount ?? 0m
        };
        var pan = panGenerator.Generate();
        card.PanEncrypted = pan.EncryptedPan;
        card.PanHash = pan.PanHash;
        card.Last4 = pan.Last4;
        var limit = new CardLimit { CardId = card.Id, PerTransactionAmount = 500m, DailyAmount = 1500m };
        card.Limit = limit;
        var order = new CardOrder
        {
            CustomerId = customerId,
            CardId = card.Id,
            IdempotencyKey = idempotencyKey,
            Status = CardOrderStatus.ISSUED,
            CreatedAt = now
        };
        repository.Add(card, limit, order);
        await repository.SaveChangesAsync(ct);
        return new CardOrderView(order.Id, card.Id, order.Status, now);
    }

    public async Task<CardAuthorizationView> AuthorizeAsync(
        string networkRequestId,
        string pan,
        decimal amount,
        string currency,
        string merchantName,
        string merchantCountry,
        CancellationToken ct = default)
    {
        var saved = await repository.GetAuthorizationByNetworkRequestIdAsync(networkRequestId, ct);
        if (saved is not null)
            return AuthorizationView(saved);
        if (string.IsNullOrWhiteSpace(networkRequestId) || pan.Length != 16)
            return new CardAuthorizationView(Guid.Empty, AuthorizationStatus.DECLINED, "VALIDATION_ERROR");

        var card = await repository.GetCardByPanHashAsync(panGenerator.HashPan(pan), ct);
        if (card is null)
            return new CardAuthorizationView(Guid.Empty, AuthorizationStatus.DECLINED, "CARD_NOT_FOUND");
        var authorization = new CardAuthorization
        {
            NetworkRequestId = networkRequestId,
            CardId = card.Id,
            CustomerId = card.CustomerId,
            Amount = amount,
            Currency = currency,
            MerchantName = merchantName,
            MerchantCountry = merchantCountry,
            Status = AuthorizationStatus.DECLINED,
            CreatedAt = clock.UtcNow
        };
        repository.Add(authorization);
        await repository.SaveChangesAsync(ct);

        var customer = await crm.GetCustomerByIdAsync(card.CustomerId, ct);
        if (card.Status != CardStatus.ACTIVE || customer?.Status != CustomerStatus.ACTIVE)
            authorization.DeclineReason = "CARD_NOT_ACTIVE";
        else if (currency != "EUR")
            authorization.DeclineReason = "CURRENCY_NOT_SUPPORTED";
        else if (card.Limit is null || amount > card.Limit.PerTransactionAmount)
            authorization.DeclineReason = "LIMIT_EXCEEDED";
        else
        {
            var localNow = TimeZoneInfo.ConvertTime(clock.UtcNow,
                GetEuropeVilniusTimeZone());
            var from = new DateTimeOffset(
                localNow.Date,
                localNow.Offset).ToUniversalTime();
            var to = from.AddDays(1);
            var dailySpent = await repository.GetDailyApprovedAndCompletedAmountAsync(
                card.Id, from, to, ct);
            if (dailySpent + amount > card.Limit.DailyAmount)
                authorization.DeclineReason = "DAILY_LIMIT_EXCEEDED";
        }
        if (authorization.DeclineReason is null)
        {
            if (aml is not null)
            {
                try
                {
                    var screening = await aml.ScreenAsync(new ScreeningRequest(
                        authorization.Id,
                        ScreeningSource.CARD,
                        card.CustomerId,
                        card.Type == CardType.DEBIT ? card.AccountId : null,
                        card.CustomerId,
                        "OUTGOING",
                        amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                        "EUR",
                        amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                        merchantName,
                        null,
                        merchantCountry,
                        clock.UtcNow), ct);
                    if (screening.Decision == ScreeningDecision.HOLD)
                        authorization.DeclineReason = "AML_HOLD";
                }
                catch (Exception)
                {
                    authorization.DeclineReason = amount > 1000m
                        ? "AML_UNAVAILABLE"
                        : null;
                }
            }
        }

        if (authorization.DeclineReason is null)
        {
            if (card.Type == CardType.DEBIT)
            {
                var account = await cbs.GetAccountAsync(card.AccountId, ct);
                if (account is null || account.CustomerId != card.CustomerId
                    || account.Status != AccountStatus.OPEN)
                    authorization.DeclineReason = "ACCOUNT_NOT_OPEN";
                else
                {
                    try
                    {
                        var hold = await cbs.CreateHoldAsync(
                            new CreateHoldRequest(card.AccountId, amount, "EUR", HoldReferenceType.CARD_AUTHORIZATION, authorization.Id, clock.UtcNow.AddDays(7)),
                            $"card-network:{networkRequestId}",
                            ct);
                        authorization.HoldId = hold.HoldId;
                        authorization.TransactionId = hold.TransactionId;
                    }
                    catch (EBank.BuildingBlocks.Errors.EBankException ex)
                    {
                        authorization.DeclineReason = ex.Code switch
                        {
                            "DAILY_LIMIT_EXCEEDED" => "DAILY_LIMIT_EXCEEDED",
                            "ACCOUNT_NOT_OPEN" => "ACCOUNT_NOT_OPEN",
                            "INSUFFICIENT_FUNDS" => "INSUFFICIENT_FUNDS",
                            _ => "CBS_UNAVAILABLE"
                        };
                    }
                    catch (Exception)
                    {
                        authorization.DeclineReason = "CBS_UNAVAILABLE";
                    }
                }
            }
            else
            {
                var available = (card.CreditLimit ?? 0m) - card.OutstandingAmount - card.PendingAmount;
                if (amount > available)
                    authorization.DeclineReason = "INSUFFICIENT_CREDIT";
                else
                    card.PendingAmount += amount;
            }
        }

        if (authorization.DeclineReason is null)
            authorization.Status = AuthorizationStatus.APPROVED;
        await repository.SaveChangesAsync(ct);
        if (authorization.Status == AuthorizationStatus.APPROVED)
        {
            await eventBus.PublishAsync("Cards", new CardTransactionAuthorizedEvent(
                authorization.CustomerId,
                authorization.CustomerId,
                authorization.Id,
                authorization.CardId,
                authorization.TransactionId,
                authorization.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                authorization.Currency,
                authorization.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
                authorization.MerchantName,
                authorization.MerchantCountry,
                card.Last4), ct);
        }
        return AuthorizationView(authorization);
    }

    public async Task<CardAuthorizationView> CompleteAsync(Guid authorizationId, decimal? finalAmount, CancellationToken ct = default)
    {
        var authorization = await repository.GetAuthorizationAsync(authorizationId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (authorization.Status != AuthorizationStatus.APPROVED)
            throw CardsErrors.InvalidState();
        if (finalAmount is > 0m && finalAmount > authorization.Amount)
            throw CardsErrors.Validation("Final amount cannot exceed the reserved amount.");

        var card = await repository.GetCardAsync(authorization.CustomerId, authorization.CardId, ct);
        if (card is null)
            throw CardsErrors.CardNotFound();
        var completedAmount = finalAmount ?? authorization.Amount;
        authorization.FinalAmount = completedAmount;
        authorization.Status = AuthorizationStatus.COMPLETED;
        authorization.CompletedAt = clock.UtcNow;
        if (card.Type == CardType.DEBIT)
        {
            if (authorization.HoldId is not null)
                await cbs.CaptureHoldAsync(authorization.HoldId.Value, new CaptureHoldRequest(completedAmount), ct);
        }
        else
        {
            card.PendingAmount = Math.Max(0m, card.PendingAmount - authorization.Amount);
            card.OutstandingAmount += completedAmount;
        }
        await repository.SaveChangesAsync(ct);
        return AuthorizationView(authorization);
    }

    public async Task<CardAuthorizationView> CancelAsync(Guid authorizationId, CancellationToken ct = default)
    {
        var authorization = await repository.GetAuthorizationAsync(authorizationId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (authorization.Status == AuthorizationStatus.CANCELLED)
            return AuthorizationView(authorization);
        if (authorization.Status != AuthorizationStatus.APPROVED)
            throw CardsErrors.InvalidState();
        authorization.Status = AuthorizationStatus.CANCELLED;
        if (authorization.HoldId is not null)
            await cbs.CancelHoldAsync(authorization.HoldId.Value, ct);
        var card = await repository.GetCardAsync(authorization.CustomerId, authorization.CardId, ct);
        if (card is not null && card.Type == CardType.CREDIT)
            card.PendingAmount = Math.Max(0m, card.PendingAmount - authorization.Amount);
        await repository.SaveChangesAsync(ct);
        return AuthorizationView(authorization);
    }

    public async Task<int> ExpireCardsAndReservationsAsync(CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(clock.UtcNow, GetEuropeVilniusTimeZone()).DateTime);
        var cards = await repository.GetCardsWithExpiredStatusAsync(today, ct);
        foreach (var card in cards)
            card.Status = CardStatus.EXPIRED;

        var expiredAuthorizations = await repository.GetExpiredAuthorizationsAsync(clock.UtcNow, ct);
        foreach (var authorization in expiredAuthorizations)
        {
            authorization.Status = AuthorizationStatus.EXPIRED;
            var card = await repository.GetCardAsync(authorization.CustomerId, authorization.CardId, ct);
            if (card is not null && card.Type == CardType.CREDIT)
                card.PendingAmount = Math.Max(0m, card.PendingAmount - authorization.Amount);
        }
        await repository.SaveChangesAsync(ct);
        return cards.Count + expiredAuthorizations.Count;
    }

    public async Task<CardRepaymentView> StartRepaymentAsync(
        Guid customerId,
        Guid cardId,
        Guid accountId,
        decimal amount,
        string? idempotencyKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw CardsErrors.Validation("The Idempotency-Key header is required.");
        if (idempotencyKey.Length > 200)
            throw CardsErrors.Validation("The Idempotency-Key header cannot exceed 200 characters.");
        var existing = await repository.GetRepaymentByIdempotencyKeyAsync(customerId, idempotencyKey, ct);
        if (existing is not null)
            return CardRepaymentView.From(existing);
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (card.Type != CardType.CREDIT)
            throw CardsErrors.InvalidState();
        if (amount <= 0m || amount > card.OutstandingAmount)
            throw CardsErrors.AmountAboveOutstanding();
        var account = await cbs.GetAccountAsync(accountId, ct);
        if (account is null || account.CustomerId != customerId
            || account.Status != AccountStatus.OPEN || account.Currency != "EUR")
            throw CardsErrors.AccountNotOpen();
        var repayment = new CardRepayment
        {
            CardId = cardId,
            CustomerId = customerId,
            AccountId = accountId,
            IdempotencyKey = idempotencyKey,
            Amount = amount,
            Status = RepaymentStatus.PENDING,
            CreatedAt = clock.UtcNow
        };
        repository.Add(repayment);
        await repository.SaveChangesAsync(ct);
        return CardRepaymentView.From(repayment);
    }

    public async Task<CardRepaymentView> ConfirmRepaymentAsync(
        Guid customerId,
        Guid cardId,
        Guid repaymentId,
        string? scaToken,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(scaToken))
            throw CardsErrors.ScaCodeInvalid();
        var repayment = await repository.GetRepaymentAsync(cardId, repaymentId, ct)
            ?? throw CardsErrors.CardNotFound();
        if (repayment.Status == RepaymentStatus.COMPLETED)
            return CardRepaymentView.From(repayment);
        if (repayment.CustomerId != customerId)
            throw CardsErrors.CustomerNotEligible();
        var card = await repository.GetCardAsync(customerId, cardId, ct)
            ?? throw CardsErrors.CardNotFound();
        var validation = await cbs.ValidateScaTokenAsync(
            new ValidateScaTokenRequest(scaToken, OtpPurpose.CARD_REPAYMENT, repaymentId), ct);
        if (!validation.Valid)
            throw CardsErrors.ScaCodeInvalid();
        Exception? lastFailure = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await cbs.DebitPostingAsync(
                    new PostingRequest(repayment.AccountId, repayment.Amount, "EUR", TransactionType.CARD_REPAYMENT, repayment.Id),
                    $"card-repayment:{repayment.Id}",
                    ct);
                lastFailure = null;
                break;
            }
            catch (EBank.BuildingBlocks.Errors.EBankException ex)
                when (ex.Code is "INSUFFICIENT_FUNDS" or "ACCOUNT_NOT_OPEN")
            {
                repayment.Status = RepaymentStatus.FAILED;
                await repository.SaveChangesAsync(ct);
                throw;
            }
            catch (Exception ex)
            {
                lastFailure = ex;
                if (attempt < 3)
                    await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), ct);
            }
        }
        if (lastFailure is not null)
        {
            repayment.Status = RepaymentStatus.FAILED;
            await repository.SaveChangesAsync(ct);
            throw new EBank.BuildingBlocks.Errors.EBankException(
                "SERVICE_UNAVAILABLE",
                "The repayment could not be completed after retry.",
                503);
        }
        repayment.Status = RepaymentStatus.COMPLETED;
        card.OutstandingAmount = Math.Max(0m, card.OutstandingAmount - repayment.Amount);
        await repository.SaveChangesAsync(ct);
        return CardRepaymentView.From(repayment);
    }

    private static CardAuthorizationView AuthorizationView(CardAuthorization authorization) =>
        new(authorization.Id, authorization.Status, authorization.DeclineReason);

    private static TimeZoneInfo GetEuropeVilniusTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Vilnius"); }
        catch { return TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw"); }
    }
}

public sealed record CardLimitView(Guid CardId, string PerTransactionAmount, string DailyAmount);

public sealed record CardAuthorizationView(Guid AuthorizationId, AuthorizationStatus Result, string? ReasonCode);

public sealed record CardRepaymentView(Guid Id, Guid CardId, Guid AccountId, string Amount, RepaymentStatus Status)
{
    public static CardRepaymentView From(CardRepayment repayment) => new(
        repayment.Id,
        repayment.CardId,
        repayment.AccountId,
        repayment.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
        repayment.Status);
}

public sealed record CardOrderView(Guid Id, Guid? CardId, CardOrderStatus Status, DateTimeOffset CreatedAt);

public sealed record CardView(
    Guid Id,
    CardType Type,
    string Last4,
    CardStatus Status,
    DateOnly ExpiresAt,
    Guid AccountId,
    string? CreditLimit,
    string? OutstandingAmount,
    string? AvailableCredit)
{
    public static CardView From(Card card) =>
        new(
            card.Id,
            card.Type,
            card.Last4,
            card.Status,
            card.ExpiresAt,
            card.AccountId,
            card.Type == CardType.CREDIT
                ? card.CreditLimit?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                : null,
            card.Type == CardType.CREDIT
                ? card.OutstandingAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                : null,
            card.Type == CardType.CREDIT
                ? ((card.CreditLimit ?? 0m) - card.OutstandingAmount - card.PendingAmount).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                : null);
}

public sealed record CardDetailsView(
    CardView Card,
    string PerTransactionAmount,
    string DailyAmount,
    string? CreditLimit,
    string? OutstandingAmount,
    string? AvailableCredit)
{
    public static CardDetailsView From(Card card)
    {
        var limit = card.Limit ?? throw CardsErrors.CardLimitMissing();
        return new CardDetailsView(
            CardView.From(card),
            limit.PerTransactionAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            limit.DailyAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
            card.Type == CardType.CREDIT
                ? card.CreditLimit?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                : null,
            card.Type == CardType.CREDIT
                ? card.OutstandingAmount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                : null,
            card.Type == CardType.CREDIT
                ? ((card.CreditLimit ?? 0m) - card.OutstandingAmount - card.PendingAmount).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                : null);
    }
}

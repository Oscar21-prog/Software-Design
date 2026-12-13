using System.Globalization;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cards.Contracts.Events;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using CbsDirection = EBank.Cbs.Contracts.Enums.TransactionDirection;
using CrmCustomerType = EBank.Crm.Contracts.Enums.CustomerType;
using CrmKycStatus = EBank.Crm.Contracts.Enums.KycStatus;
using CrmRiskLevel = EBank.Crm.Contracts.Enums.RiskLevel;
using KycRiskLevel = EBank.Kyc.Contracts.Enums.RiskLevel;

namespace EBank.Aml.Application;

// Idempotent AML event consumers (spec §3.5, §11.3.1 A4/A5/A7, §11.7.3, §11.8.3).

/// <summary>
/// Consumes TRANSACTION_COMPLETED from CBS: updates AmlTransaction for R2 (24h rolling window)
/// and checks transactions that were executed without prior screening (F1 A5).
/// </summary>
public sealed class TransactionCompletedHandler(IAmlRepository repository, IClock clock)
    : IIntegrationEventHandler<TransactionCompletedEvent>
{
    public async Task HandleAsync(Guid eventId, TransactionCompletedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(TransactionCompletedHandler), ct))
            return;

        // CBS publishes two TRANSACTION_COMPLETED events for an INTERNAL transfer with the same TransactionId
        // (one OUTGOING for the sender and one INCOMING for the recipient, spec §8.5.2).
        // Ignore the INCOMING copy of an internal transfer to avoid a primary-key collision on AmlTransaction.Id.
        if (@event.Direction == CbsDirection.INCOMING && @event.Type == TransactionType.INTERNAL)
        {
            await repository.SaveChangesAsync(ct); // persist inbox deduplication row
            return;
        }

        var existing = await repository.GetTransactionAsync(@event.TransactionId, ct);
        if (existing is not null)
        {
            existing.Status = AmlTransactionStatus.COMPLETED;
            if (string.IsNullOrWhiteSpace(existing.CounterpartyName) && !string.IsNullOrWhiteSpace(@event.CounterpartyName))
                existing.CounterpartyName = @event.CounterpartyName.Trim();
            if (string.IsNullOrWhiteSpace(existing.CounterpartyCountry) && !string.IsNullOrWhiteSpace(@event.CounterpartyCountry))
                existing.CounterpartyCountry = @event.CounterpartyCountry.Trim().ToUpperInvariant();

            await repository.SaveChangesAsync(ct);
            return;
        }

        // Transaction was not screened before execution (e.g., F1 A4 <= 1,000 EUR fallback or incoming external payment).
        var now = clock.UtcNow;
        var direction = @event.Direction == CbsDirection.OUTGOING
            ? Domain.TransactionDirection.OUTGOING
            : Domain.TransactionDirection.INCOMING;
        var country = @event.CounterpartyCountry?.Trim().ToUpperInvariant();
        var amount = Math.Abs(@event.Amount);
        var amountEur = Math.Abs(@event.AmountEur);

        var tx = new AmlTransaction
        {
            Id = @event.TransactionId,
            Source = ScreeningSource.PAYMENT,
            CustomerId = @event.CustomerId,
            AccountId = @event.AccountId,
            InitiatedByUserId = @event.UserId,
            Direction = direction,
            Amount = amount,
            Currency = @event.Currency.Trim().ToUpperInvariant(),
            AmountEur = amountEur,
            CounterpartyName = @event.CounterpartyName?.Trim(),
            CounterpartyCountry = country,
            Status = AmlTransactionStatus.COMPLETED,
            CreatedAt = now
        };
        repository.Add(tx);

        // F1 A5 / AML-04: check unscreened outgoing transaction against active rules; alert has held = false.
        if (direction == Domain.TransactionDirection.OUTGOING)
        {
            await PostExecutionScreeningHelper.ScreenUnscreenedOutgoingAsync(repository, tx, now, ct);
        }

        await repository.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Consumes CARD_TRANSACTION_AUTHORIZED from Cards (AML-04; spec §11.3.1 A5/A6, §11.8.3):
/// updates AmlTransaction if already screened, or persists and evaluates active rules (including R2)
/// for unscreened card transactions (e.g., &lt;= 1,000 EUR fallback), creating an alert with held = false.
/// </summary>
public sealed class CardTransactionAuthorizedHandler(IAmlRepository repository, IClock clock)
    : IIntegrationEventHandler<CardTransactionAuthorizedEvent>
{
    public async Task HandleAsync(Guid eventId, CardTransactionAuthorizedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(CardTransactionAuthorizedHandler), ct))
            return;

        var existing = await repository.GetTransactionAsync(@event.CardAuthorizationId, ct);
        if (existing is not null)
        {
            existing.Status = AmlTransactionStatus.COMPLETED;
            if (string.IsNullOrWhiteSpace(existing.CounterpartyName) && !string.IsNullOrWhiteSpace(@event.MerchantName))
                existing.CounterpartyName = @event.MerchantName.Trim();
            if (string.IsNullOrWhiteSpace(existing.CounterpartyCountry) && !string.IsNullOrWhiteSpace(@event.MerchantCountry))
                existing.CounterpartyCountry = @event.MerchantCountry.Trim().ToUpperInvariant();

            await repository.SaveChangesAsync(ct);
            return;
        }

        var now = clock.UtcNow;
        var amount = ParseAmount(@event.Amount);
        var amountEur = ParseAmount(@event.AmountEur);
        var country = @event.MerchantCountry?.Trim().ToUpperInvariant();

        var tx = new AmlTransaction
        {
            Id = @event.CardAuthorizationId,
            Source = ScreeningSource.CARD,
            CustomerId = @event.CustomerId,
            AccountId = null,
            InitiatedByUserId = @event.UserId,
            Direction = Domain.TransactionDirection.OUTGOING,
            Amount = amount,
            Currency = string.IsNullOrWhiteSpace(@event.Currency) ? "EUR" : @event.Currency.Trim().ToUpperInvariant(),
            AmountEur = amountEur,
            CounterpartyName = @event.MerchantName?.Trim(),
            CounterpartyIban = null,
            CounterpartyCountry = country,
            Status = AmlTransactionStatus.COMPLETED,
            CreatedAt = now
        };
        repository.Add(tx);

        // AML-04 / F1 A5 & A6: screen unscreened card transaction against all active rules; held = false.
        await PostExecutionScreeningHelper.ScreenUnscreenedOutgoingAsync(repository, tx, now, ct);

        await repository.SaveChangesAsync(ct);
    }

    private static decimal ParseAmount(string? raw) =>
        decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? Math.Abs(parsed)
            : 0m;
}

internal static class PostExecutionScreeningHelper
{
    public static async Task ScreenUnscreenedOutgoingAsync(
        IAmlRepository repository,
        AmlTransaction tx,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var customer = await repository.GetCustomerAsync(tx.CustomerId, ct);
        var riskLevel = customer?.KycRiskLevel ?? Domain.RiskLevel.LOW;
        var activeRules = await repository.ListActiveRulesAsync(ct);
        var highRiskCountries = await repository.GetHighRiskCountryCodesAsync(ct);
        var scoringConfig = AmlScoringConfig.FromDictionary(await repository.GetConfigAsync(ct));

        IReadOnlyList<AmlTransaction> recentOutgoing = [];
        var maxPeriodHours = activeRules
            .Where(r => r.Type == RuleType.VELOCITY && r.PeriodHours is > 0)
            .Select(r => r.PeriodHours!.Value)
            .DefaultIfEmpty(0)
            .Max();
        if (maxPeriodHours > 0)
        {
            recentOutgoing = await repository.ListCompletedOutgoingSinceAsync(
                tx.CustomerId,
                now.AddHours(-maxPeriodHours),
                now,
                ct);
        }

        var eval = AmlRuleEvaluator.Evaluate(
            new RuleEvaluationInput(tx.Id, tx.AmountEur, tx.CounterpartyCountry ?? string.Empty, now, riskLevel, recentOutgoing),
            activeRules,
            highRiskCountries,
            scoringConfig);

        if (eval.MatchedRules.Count > 0 && await repository.GetAlertByReferenceIdAsync(tx.Id, ct) is null)
        {
            var openCase = await repository.GetOpenCaseByCustomerAsync(tx.CustomerId, ct);
            repository.Add(new AmlAlert
            {
                Id = Guid.NewGuid(),
                ReferenceId = tx.Id,
                Source = tx.Source,
                CustomerId = tx.CustomerId,
                CaseId = openCase?.Id,
                RiskScore = eval.RiskScore,
                RuleCodes = eval.MatchedRules.Select(r => r.Code).ToList(),
                Reason = AlertReason.RULE_MATCH,
                Held = false, // F1 A5/A6: already executed, nothing is held
                Status = openCase is not null ? AlertStatus.IN_CASE : AlertStatus.NEW,
                CreatedAt = now
            });
        }
    }
}

/// <summary>
/// Consumes AML_SCREENING_FAILED from CBS (F1 A4): creates a manual-review alert
/// with reason SCREENING_FAILED, empty rule codes, risk score 100, and held = true.
/// </summary>
public sealed class AmlScreeningFailedHandler(IAmlRepository repository, IClock clock)
    : IIntegrationEventHandler<AmlScreeningFailedEvent>
{
    public async Task HandleAsync(Guid eventId, AmlScreeningFailedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(AmlScreeningFailedHandler), ct))
            return;

        var now = clock.UtcNow;

        // Ensure an AmlTransaction placeholder exists (AML_SCREENING_FAILED only carries transactionId + customerId).
        var existingTx = await repository.GetTransactionAsync(@event.TransactionId, ct);
        if (existingTx is null)
        {
            repository.Add(new AmlTransaction
            {
                Id = @event.TransactionId,
                Source = ScreeningSource.PAYMENT,
                CustomerId = @event.CustomerId,
                Direction = Domain.TransactionDirection.OUTGOING,
                Amount = 0m,
                Currency = "EUR",
                AmountEur = 0m,
                Status = AmlTransactionStatus.ON_HOLD,
                CreatedAt = now
            });
        }
        else
        {
            existingTx.Status = AmlTransactionStatus.ON_HOLD;
        }

        if (await repository.GetAlertByReferenceIdAsync(@event.TransactionId, ct) is null)
        {
            var openCase = await repository.GetOpenCaseByCustomerAsync(@event.CustomerId, ct);
            repository.Add(new AmlAlert
            {
                Id = Guid.NewGuid(),
                ReferenceId = @event.TransactionId,
                Source = ScreeningSource.PAYMENT,
                CustomerId = @event.CustomerId,
                CaseId = openCase?.Id,
                RiskScore = 100,
                RuleCodes = [],
                Reason = AlertReason.SCREENING_FAILED,
                Held = true,
                Status = openCase is not null ? AlertStatus.IN_CASE : AlertStatus.NEW,
                CreatedAt = now
            });
        }

        await repository.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Consumes SCREENING_REQUESTED from KYC (AML-14; spec §11.7.1, §11.7.3, §11.8.3):
/// updates AmlCustomer when partyRole = SUBJECT, matches against SANCTIONS/PEP watchlists,
/// and publishes SCREENING_COMPLETED.
/// </summary>
public sealed class ScreeningRequestedHandler(
    IAmlRepository repository,
    IEventBus eventBus,
    IClock clock) : IIntegrationEventHandler<ScreeningRequestedEvent>
{
    public async Task HandleAsync(Guid eventId, ScreeningRequestedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(ScreeningRequestedHandler), ct))
            return;

        if (@event.PartyRole == PartyRole.SUBJECT)
        {
            var customer = await AmlCustomerReplicaHelper.GetOrCreateAsync(repository, @event.CustomerId, clock.UtcNow, ct);
            customer.Name = (@event.Name ?? string.Empty).Trim();
            customer.Type = @event.SubjectType == SubjectType.LEGAL_ENTITY
                ? AmlCustomerType.LEGAL_ENTITY
                : AmlCustomerType.INDIVIDUAL;
            customer.IdentificationCode = (@event.PersonalCodeOrRegistrationNumber ?? string.Empty).Trim();
            customer.UpdatedAt = clock.UtcNow;
        }

        var entries = await repository.ListWatchlistEntriesAsync(ct);
        var matches = WatchlistMatcher.Match(
            @event.Name ?? string.Empty,
            @event.BirthDate,
            @event.PersonalCodeOrRegistrationNumber,
            entries);

        await repository.SaveChangesAsync(ct);

        var result = matches.Count > 0 ? ScreeningResult.HIT : ScreeningResult.CLEAR;
        await eventBus.PublishAsync(
            "AML",
            new ScreeningCompletedEvent(@event.ScreeningId, @event.CustomerId, result, matches),
            ct);
    }
}

/// <summary>Consumes KYC_APPROVED from KYC: updates kycRiskLevel and kycStatus = APPROVED in AmlCustomer.</summary>
public sealed class KycApprovedHandler(IAmlRepository repository, IClock clock)
    : IIntegrationEventHandler<KycApprovedEvent>
{
    public async Task HandleAsync(Guid eventId, KycApprovedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(KycApprovedHandler), ct))
            return;

        var customer = await AmlCustomerReplicaHelper.GetOrCreateAsync(repository, @event.CustomerId, clock.UtcNow, ct);
        customer.KycRiskLevel = @event.RiskLevel switch
        {
            KycRiskLevel.LOW => Domain.RiskLevel.LOW,
            KycRiskLevel.MEDIUM => Domain.RiskLevel.MEDIUM,
            KycRiskLevel.HIGH => Domain.RiskLevel.HIGH,
            _ => Domain.RiskLevel.LOW
        };
        customer.KycStatus = AmlKycStatus.APPROVED;
        customer.UpdatedAt = clock.UtcNow;

        await repository.SaveChangesAsync(ct);
    }
}

/// <summary>Consumes KYC_REJECTED from KYC: updates kycStatus = REJECTED in AmlCustomer (F1 A7).</summary>
public sealed class KycRejectedHandler(IAmlRepository repository, IClock clock)
    : IIntegrationEventHandler<KycRejectedEvent>
{
    public async Task HandleAsync(Guid eventId, KycRejectedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(KycRejectedHandler), ct))
            return;

        var customer = await AmlCustomerReplicaHelper.GetOrCreateAsync(repository, @event.CustomerId, clock.UtcNow, ct);
        customer.KycStatus = AmlKycStatus.REJECTED;
        customer.UpdatedAt = clock.UtcNow;

        await repository.SaveChangesAsync(ct);
    }
}

/// <summary>Consumes CUSTOMER_ACTIVATED from CRM: stores customerSince (and initial type/risk if missing).</summary>
public sealed class CustomerActivatedHandler(IAmlRepository repository, IClock clock)
    : IIntegrationEventHandler<CustomerActivatedEvent>
{
    public async Task HandleAsync(Guid eventId, CustomerActivatedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(CustomerActivatedHandler), ct))
            return;

        var customer = await AmlCustomerReplicaHelper.GetOrCreateAsync(repository, @event.CustomerId, clock.UtcNow, ct);
        customer.Type = @event.Type == CrmCustomerType.LEGAL_ENTITY
            ? AmlCustomerType.LEGAL_ENTITY
            : AmlCustomerType.INDIVIDUAL;
        customer.CustomerSince = DateOnly.FromDateTime(@event.ActivatedAt.UtcDateTime);

        // Resilience if CUSTOMER_ACTIVATED arrives before KYC_APPROVED.
        customer.KycRiskLevel ??= @event.RiskLevel switch
        {
            CrmRiskLevel.LOW => Domain.RiskLevel.LOW,
            CrmRiskLevel.MEDIUM => Domain.RiskLevel.MEDIUM,
            CrmRiskLevel.HIGH => Domain.RiskLevel.HIGH,
            _ => Domain.RiskLevel.LOW
        };
        if (customer.KycStatus is null && @event.KycStatus == CrmKycStatus.APPROVED)
            customer.KycStatus = AmlKycStatus.APPROVED;

        customer.UpdatedAt = clock.UtcNow;

        await repository.SaveChangesAsync(ct);
    }
}

internal static class AmlCustomerReplicaHelper
{
    public static async Task<AmlCustomer> GetOrCreateAsync(
        IAmlRepository repository,
        Guid customerId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var customer = await repository.GetCustomerAsync(customerId, ct);
        if (customer is not null) return customer;

        customer = new AmlCustomer
        {
            CustomerId = customerId,
            Name = string.Empty,
            Type = AmlCustomerType.INDIVIDUAL,
            IdentificationCode = string.Empty,
            UpdatedAt = now
        };
        repository.Add(customer);
        return customer;
    }
}

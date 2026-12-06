using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cards.Contracts.Events;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Events;
using EBank.Loans.Contracts.Events;
using EBank.Notification.Domain;
using EBank.Notification.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Notification.Application;

/// <summary>
/// Spec §3.5 & §12.8.2: Consumes all domain events targeted at Notification,
/// keeps the minimized RecipientContact replica in sync, and invokes NotificationDispatcher.
/// </summary>
public sealed class NotificationEventHandlers(
    NotificationDbContext db,
    NotificationDispatcher dispatcher,
    IClock clock) :
    IIntegrationEventHandler<CustomerRegisteredEvent>,
    IIntegrationEventHandler<CustomerProfileUpdatedEvent>,
    IIntegrationEventHandler<ConsentChangedEvent>,
    IIntegrationEventHandler<KycApprovedEvent>,
    IIntegrationEventHandler<KycInfoRequestedEvent>,
    IIntegrationEventHandler<AccountOpenedEvent>,
    IIntegrationEventHandler<AccountStatusChangedEvent>,
    IIntegrationEventHandler<MandateChangedEvent>,
    IIntegrationEventHandler<PaymentPendingApprovalEvent>,
    IIntegrationEventHandler<PaymentRejectedEvent>,
    IIntegrationEventHandler<TransactionFailedEvent>,
    IIntegrationEventHandler<TransactionCompletedEvent>,
    IIntegrationEventHandler<OtpRequestedEvent>,
    IIntegrationEventHandler<NewDeviceLoginEvent>,
    IIntegrationEventHandler<TransactionRejectedEvent>,
    IIntegrationEventHandler<CardTransactionAuthorizedEvent>,
    IIntegrationEventHandler<CardBlockedEvent>,
    IIntegrationEventHandler<LoanInstallmentDueEvent>,
    IIntegrationEventHandler<LoanInstallmentMissedEvent>
{
    public async Task HandleAsync(Guid eventId, CustomerRegisteredEvent @event, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var lang = @event.Language == Language.LT ? NotificationLanguage.LT : NotificationLanguage.EN;

        var contact = await db.Contacts.FirstOrDefaultAsync(x => x.UserId == @event.UserId, ct);
        if (contact is null)
        {
            db.Contacts.Add(new RecipientContact
            {
                UserId = @event.UserId,
                CustomerId = @event.CustomerId,
                Email = @event.Email.Trim(),
                Phone = @event.Phone?.Trim(),
                UpdatedAt = now
            });
        }
        else
        {
            contact.CustomerId = @event.CustomerId;
            contact.Email = @event.Email.Trim();
            contact.Phone = @event.Phone?.Trim();
            contact.UpdatedAt = now;
        }

        var settings = await db.Settings.FirstOrDefaultAsync(x => x.UserId == @event.UserId, ct);
        if (settings is null)
        {
            db.Settings.Add(new NotificationSettings
            {
                UserId = @event.UserId,
                Language = lang,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);

        await dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            CustomerRegisteredEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?> { ["name"] = @event.DisplayName }
        ), ct);
    }

    public async Task HandleAsync(Guid eventId, CustomerProfileUpdatedEvent @event, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var contact = await db.Contacts.FirstOrDefaultAsync(x => x.UserId == @event.UserId, ct);
        if (contact is null)
        {
            db.Contacts.Add(new RecipientContact
            {
                UserId = @event.UserId,
                CustomerId = @event.CustomerId,
                Email = @event.Email?.Trim(),
                Phone = @event.Phone?.Trim(),
                UpdatedAt = now
            });
        }
        else
        {
            contact.CustomerId = @event.CustomerId;
            if (!string.IsNullOrWhiteSpace(@event.Email))
                contact.Email = @event.Email.Trim();
            if (!string.IsNullOrWhiteSpace(@event.Phone))
                contact.Phone = @event.Phone.Trim();
            contact.UpdatedAt = now;
        }

        var lang = @event.Language == Language.LT ? NotificationLanguage.LT : NotificationLanguage.EN;
        var settings = await db.Settings.FirstOrDefaultAsync(x => x.UserId == @event.UserId, ct);
        if (settings is null)
        {
            db.Settings.Add(new NotificationSettings { UserId = @event.UserId, Language = lang, UpdatedAt = now });
        }
        else
        {
            settings.Language = lang;
            settings.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task HandleAsync(Guid eventId, ConsentChangedEvent @event, CancellationToken ct = default)
    {
        if (@event.Purpose != ConsentPurpose.MARKETING)
            return;

        var now = clock.UtcNow;
        var contact = await db.Contacts.FirstOrDefaultAsync(x => x.UserId == @event.UserId, ct);
        if (contact is null)
        {
            db.Contacts.Add(new RecipientContact
            {
                UserId = @event.UserId,
                CustomerId = @event.CustomerId,
                MarketingConsent = @event.Granted,
                UpdatedAt = now
            });
        }
        else
        {
            contact.MarketingConsent = @event.Granted;
            contact.UpdatedAt = now;
        }

        if (!@event.Granted)
        {
            var mktPref = await db.Preferences.FirstOrDefaultAsync(
                p => p.UserId == @event.UserId && p.Category == NotificationCategory.MARKETING, ct);
            if (mktPref is not null)
            {
                mktPref.PushEnabled = false;
                mktPref.EmailEnabled = false;
                mktPref.SmsEnabled = false;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public Task HandleAsync(Guid eventId, KycApprovedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            KycApprovedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?> { ["riskLevel"] = @event.RiskLevel.ToString() }
        ), ct);

    public Task HandleAsync(Guid eventId, KycInfoRequestedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            KycInfoRequestedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["documents"] = string.Join(", ", @event.DocumentTypes),
                ["dueAt"] = @event.DueAt.ToString("yyyy-MM-dd")
            }
        ), ct);

    public Task HandleAsync(Guid eventId, AccountOpenedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            AccountOpenedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["iban"] = @event.Iban,
                ["currency"] = @event.Currency
            }
        ), ct);

    public Task HandleAsync(Guid eventId, AccountStatusChangedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            AccountStatusChangedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["iban"] = @event.Iban,
                ["newStatus"] = @event.NewStatus.ToString()
            }
        ), ct);

    public Task HandleAsync(Guid eventId, MandateChangedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            MandateChangedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["iban"] = @event.Iban,
                ["role"] = @event.Role.ToString()
            }
        ), ct);

    public Task HandleAsync(Guid eventId, PaymentPendingApprovalEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            PaymentPendingApprovalEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount.ToString("F2"),
                ["currency"] = @event.Currency,
                ["beneficiaryName"] = @event.BeneficiaryName
            }
        ), ct);

    public Task HandleAsync(Guid eventId, PaymentRejectedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            PaymentRejectedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount.ToString("F2"),
                ["currency"] = @event.Currency,
                ["beneficiaryName"] = @event.BeneficiaryName,
                ["reason"] = @event.Reason.ToString()
            }
        ), ct);

    public Task HandleAsync(Guid eventId, TransactionFailedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            TransactionFailedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount.ToString("F2"),
                ["currency"] = @event.Currency,
                ["beneficiaryName"] = @event.BeneficiaryName,
                ["reason"] = @event.Reason.ToString()
            }
        ), ct);

    public Task HandleAsync(Guid eventId, TransactionCompletedEvent @event, CancellationToken ct = default)
    {
        var variant = @event.Direction == TransactionDirection.INCOMING ? "INCOMING" : "OUTGOING";
        return dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            TransactionCompletedEvent.EventType,
            variant,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = Math.Abs(@event.Amount).ToString("F2"),
                ["currency"] = @event.Currency,
                ["counterpartyName"] = @event.CounterpartyName ?? "-"
            }
        ), ct);
    }

    public Task HandleAsync(Guid eventId, OtpRequestedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            OtpRequestedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["code"] = @event.Code,
                ["purpose"] = @event.Purpose.ToString()
            }
        ), ct);

    public Task HandleAsync(Guid eventId, NewDeviceLoginEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            NewDeviceLoginEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["deviceName"] = @event.DeviceName,
                ["city"] = @event.City ?? "Unknown"
            }
        ), ct);

    public Task HandleAsync(Guid eventId, TransactionRejectedEvent @event, CancellationToken ct = default) =>
        // AML-11: Never disclose FNTT report to customer; uses generic T_TX_REJECTED template.
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            TransactionRejectedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["transactionId"] = @event.TransactionId.ToString()
            }
        ), ct);

    public Task HandleAsync(Guid eventId, CardTransactionAuthorizedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            CardTransactionAuthorizedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount,
                ["currency"] = @event.Currency,
                ["merchantName"] = @event.MerchantName,
                ["cardLast4"] = @event.CardLast4
            }
        ), ct);

    public Task HandleAsync(Guid eventId, CardBlockedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            CardBlockedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["cardLast4"] = @event.CardLast4
            }
        ), ct);

    public Task HandleAsync(Guid eventId, LoanInstallmentDueEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            LoanInstallmentDueEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount,
                ["dueDate"] = @event.DueDate.ToString("yyyy-MM-dd")
            }
        ), ct);

    public Task HandleAsync(Guid eventId, LoanInstallmentMissedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            LoanInstallmentMissedEvent.EventType,
            null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount,
                ["dueDate"] = @event.DueDate.ToString("yyyy-MM-dd")
            }
        ), ct);
}

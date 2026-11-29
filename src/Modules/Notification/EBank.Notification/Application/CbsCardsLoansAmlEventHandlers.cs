using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Events;
using EBank.Cards.Contracts.Events;
using EBank.Cbs.Contracts.Events;
using EBank.Loans.Contracts.Events;

namespace EBank.Notification.Application;

// ==========================================
// CBS EVENT HANDLERS (§8.10.3 -> §12.8.4)
// ==========================================

public sealed class OtpRequestedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<OtpRequestedEvent>
{
    public Task HandleAsync(Guid eventId, OtpRequestedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            OtpRequestedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?> { ["code"] = @event.Code }
        ), ct);
}

public sealed class NewDeviceLoginHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<NewDeviceLoginEvent>
{
    public Task HandleAsync(Guid eventId, NewDeviceLoginEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            NewDeviceLoginEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["deviceName"] = @event.DeviceName,
                ["city"] = string.IsNullOrWhiteSpace(@event.City) ? "Unknown" : @event.City
            }
        ), ct);
}

public sealed class AccountOpenedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<AccountOpenedEvent>
{
    public Task HandleAsync(Guid eventId, AccountOpenedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            AccountOpenedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["currency"] = @event.Currency,
                ["iban"] = @event.Iban
            }
        ), ct);
}

public sealed class AccountStatusChangedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<AccountStatusChangedEvent>
{
    public Task HandleAsync(Guid eventId, AccountStatusChangedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            AccountStatusChangedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["iban"] = @event.Iban,
                ["newStatus"] = @event.NewStatus.ToString()
            }
        ), ct);
}

public sealed class MandateChangedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<MandateChangedEvent>
{
    public Task HandleAsync(Guid eventId, MandateChangedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            MandateChangedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["iban"] = @event.Iban
            }
        ), ct);
}

public sealed class PaymentPendingApprovalHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<PaymentPendingApprovalEvent>
{
    public Task HandleAsync(Guid eventId, PaymentPendingApprovalEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            PaymentPendingApprovalEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount,
                ["currency"] = @event.Currency,
                ["beneficiaryName"] = @event.BeneficiaryName
            }
        ), ct);
}

public sealed class PaymentRejectedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<PaymentRejectedEvent>
{
    public Task HandleAsync(Guid eventId, PaymentRejectedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            PaymentRejectedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount,
                ["currency"] = @event.Currency,
                ["beneficiaryName"] = @event.BeneficiaryName
            }
        ), ct);
}

public sealed class TransactionCompletedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<TransactionCompletedEvent>
{
    public Task HandleAsync(Guid eventId, TransactionCompletedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            TransactionCompletedEvent.EventType,
            Variant: @event.Direction.ToString(), // INCOMING or OUTGOING
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount,
                ["currency"] = @event.Currency,
                ["counterpartyName"] = string.IsNullOrWhiteSpace(@event.CounterpartyName) ? "Counterparty" : @event.CounterpartyName
            }
        ), ct);
}

public sealed class TransactionFailedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<TransactionFailedEvent>
{
    public Task HandleAsync(Guid eventId, TransactionFailedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            TransactionFailedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = @event.Amount,
                ["currency"] = @event.Currency,
                ["beneficiaryName"] = @event.BeneficiaryName
            }
        ), ct);
}

// ==========================================
// CARDS EVENT HANDLERS (§9.10.3 -> §12.8.4)
// ==========================================

public sealed class CardTransactionAuthorizedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<CardTransactionAuthorizedEvent>
{
    public Task HandleAsync(Guid eventId, CardTransactionAuthorizedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            CardTransactionAuthorizedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = decimal.TryParse(@event.Amount, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var amt) ? amt : @event.Amount,
                ["currency"] = @event.Currency,
                ["merchantName"] = @event.MerchantName,
                ["cardLast4"] = @event.CardLast4
            }
        ), ct);
}

public sealed class CardBlockedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<CardBlockedEvent>
{
    public Task HandleAsync(Guid eventId, CardBlockedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            CardBlockedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["cardLast4"] = @event.CardLast4
            }
        ), ct);
}

// ==========================================
// LOANS EVENT HANDLERS (§10.8.3 -> §12.8.4)
// ==========================================

public sealed class LoanInstallmentDueHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<LoanInstallmentDueEvent>
{
    public Task HandleAsync(Guid eventId, LoanInstallmentDueEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            LoanInstallmentDueEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = decimal.TryParse(@event.Amount, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var amt) ? amt : @event.Amount,
                ["dueDate"] = @event.DueDate
            }
        ), ct);
}

public sealed class LoanInstallmentMissedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<LoanInstallmentMissedEvent>
{
    public Task HandleAsync(Guid eventId, LoanInstallmentMissedEvent @event, CancellationToken ct = default) =>
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            LoanInstallmentMissedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>
            {
                ["amount"] = decimal.TryParse(@event.Amount, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var amt) ? amt : @event.Amount
            }
        ), ct);
}

// ==========================================
// AML EVENT HANDLERS (§11.8.3 -> §12.8.4)
// ==========================================

public sealed class AmlTransactionRejectedHandler(NotificationDispatcher dispatcher)
    : IIntegrationEventHandler<TransactionRejectedEvent>
{
    public Task HandleAsync(Guid eventId, TransactionRejectedEvent @event, CancellationToken ct = default) =>
        // Spec §12.8.4 & NTF-06: TRANSACTION_REJECTED never reveals why the payment was rejected
        dispatcher.DispatchAsync(new DispatchNotificationCommand(
            eventId,
            TransactionRejectedEvent.EventType,
            Variant: null,
            @event.UserId,
            new Dictionary<string, object?>()
        ), ct);
}

using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Domain;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;

namespace EBank.Cbs.Application;

// Event consumers of CBS (spec §8.10.3, component "Event Consumer" §8.9). Each ignores an eventId it already processed.

public sealed class CustomerActivatedHandler(ICbsRepository repository, IClock clock)
    : IIntegrationEventHandler<CustomerActivatedEvent>
{
    public async Task HandleAsync(Guid eventId, CustomerActivatedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(CustomerActivatedHandler), ct)) return;
        await CustomerReplicaWriter.UpsertAsync(repository, clock, @event.CustomerId, @event.UserId,
            @event.Type, CustomerStatus.ACTIVE, @event.KycStatus, ct);
    }
}

public sealed class CustomerStatusChangedHandler(ICbsRepository repository, IClock clock)
    : IIntegrationEventHandler<CustomerStatusChangedEvent>
{
    public async Task HandleAsync(Guid eventId, CustomerStatusChangedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(CustomerStatusChangedHandler), ct)) return;
        await CustomerReplicaWriter.UpsertAsync(repository, clock, @event.CustomerId, @event.UserId,
            @event.Type, @event.NewStatus, @event.KycStatus, ct);
    }
}

internal static class CustomerReplicaWriter
{
    public static async Task UpsertAsync(ICbsRepository repository, IClock clock, Guid customerId, Guid userId,
        CustomerType type, CustomerStatus status, KycStatus kycStatus, CancellationToken ct)
    {
        var replica = await repository.GetCustomerReplicaAsync(customerId, ct);
        if (replica is null)
        {
            replica = new CustomerReplica { CustomerId = customerId };
            repository.Add(replica);
        }
        replica.UserId = userId;
        replica.IsLegalEntity = type == CustomerType.LEGAL_ENTITY;
        replica.Status = status.ToString();
        replica.KycStatus = kycStatus.ToString();
        replica.UpdatedAt = clock.UtcNow;
        await repository.SaveChangesAsync(ct);
    }
}

/// <summary>AML released an ON_HOLD transaction: processing continues at F2 step 5. Ignored in any other status.</summary>
public sealed class TransactionReleasedHandler(ICbsRepository repository, PaymentService payments)
    : IIntegrationEventHandler<TransactionReleasedEvent>
{
    public async Task HandleAsync(Guid eventId, TransactionReleasedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(TransactionReleasedHandler), ct)) return;
        var item = await OnHoldPayment.FindAsync(repository, @event.TransactionId, ct);
        if (item is null)
        {
            await repository.SaveChangesAsync(ct); // keep the inbox row
            return;
        }
        await payments.SettleAsync(item.Value.Payment, item.Value.Transaction, item.Value.Hold, ct);
    }
}

/// <summary>AML rejected an ON_HOLD transaction (F2 alternative 2C). Ignored in any other status.</summary>
public sealed class TransactionRejectedHandler(ICbsRepository repository, PaymentService payments)
    : IIntegrationEventHandler<TransactionRejectedEvent>
{
    public async Task HandleAsync(Guid eventId, TransactionRejectedEvent @event, CancellationToken ct = default)
    {
        if (!await repository.TryMarkEventProcessedAsync(eventId, nameof(TransactionRejectedHandler), ct)) return;
        var item = await OnHoldPayment.FindAsync(repository, @event.TransactionId, ct);
        if (item is null)
        {
            await repository.SaveChangesAsync(ct);
            return;
        }
        await payments.AmlRejectAsync(item.Value.Payment, item.Value.Transaction, item.Value.Hold, ct);
    }
}

internal static class OnHoldPayment
{
    public static async Task<(Payment Payment, Transaction Transaction, AccountHold Hold)?> FindAsync(
        ICbsRepository repository, Guid transactionId, CancellationToken ct)
    {
        var transaction = await repository.GetTransactionAsync(transactionId, ct);
        if (transaction is null || transaction.Status != TransactionStatus.ON_HOLD || transaction.PaymentId is null)
            return null;
        var payment = await repository.GetPaymentAsync(transaction.PaymentId.Value, ct);
        var hold = await repository.GetHoldByTransactionIdAsync(transaction.Id, ct);
        if (payment is null || hold is null) return null;
        return (payment, transaction, hold);
    }
}

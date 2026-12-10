using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using EBank.Kyc.Contracts.Events;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed class KycCaseOpenedHandler(CrmDbContext db, IClock clock)
    : IIntegrationEventHandler<KycCaseOpenedEvent>
{
    public async Task HandleAsync(Guid eventId, KycCaseOpenedEvent @event, CancellationToken ct = default)
    {
        var alreadyProcessed = await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "CRM", ct);
        if (alreadyProcessed) return;

        var customer = await db.Customers.FindAsync([@event.CustomerId], ct);
        if (customer is not null)
        {
            if (customer.Status == CustomerStatus.PROSPECT)
            {
                customer.Status = CustomerStatus.ONBOARDING;
            }
            customer.KycStatus = KycStatus.IN_PROGRESS;
            customer.UpdatedAt = clock.UtcNow;
        }

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "CRM", ProcessedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class KycApprovedHandler(CrmDbContext db, IClock clock, IEventBus eventBus)
    : IIntegrationEventHandler<KycApprovedEvent>
{
    public async Task HandleAsync(Guid eventId, KycApprovedEvent @event, CancellationToken ct = default)
    {
        var alreadyProcessed = await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "CRM", ct);
        if (alreadyProcessed) return;

        var customer = await db.Customers.FindAsync([@event.CustomerId], ct);
        if (customer is not null)
        {
            var oldStatus = customer.Status;
            var now = clock.UtcNow;

            customer.KycStatus = KycStatus.APPROVED;
            customer.RiskLevel = (RiskLevel)@event.RiskLevel;
            customer.NextReviewDate = @event.NextReviewDate;
            customer.UpdatedAt = now;

            if (customer.Status == CustomerStatus.ONBOARDING || customer.Status == CustomerStatus.PROSPECT)
            {
                customer.Status = CustomerStatus.ACTIVE;
                customer.Version++;

                db.CustomerChangeLogs.Add(new CustomerChangeLog
                {
                    CustomerId = customer.Id,
                    ChangeType = ChangeType.STATUS,
                    Field = "Status",
                    OldValue = oldStatus.ToString(),
                    NewValue = CustomerStatus.ACTIVE.ToString(),
                    Reason = "KYC_APPROVED",
                    Actor = "SYSTEM",
                    ActorType = ActorType.SYSTEM,
                    CreatedAt = now
                });

                var activatedEvent = new CustomerActivatedEvent(
                    CustomerId: customer.Id,
                    UserId: customer.UserId,
                    Type: customer.Type,
                    KycStatus: customer.KycStatus,
                    RiskLevel: customer.RiskLevel,
                    ActivatedAt: now
                );
                await eventBus.PublishAsync("CRM", activatedEvent, ct);
            }
            else if (customer.Status == CustomerStatus.RESTRICTED && customer.StatusReason == StatusReason.KYC_EXPIRED)
            {
                customer.Status = CustomerStatus.ACTIVE;
                customer.StatusReason = null;
                customer.Version++;

                db.CustomerChangeLogs.Add(new CustomerChangeLog
                {
                    CustomerId = customer.Id,
                    ChangeType = ChangeType.STATUS,
                    Field = "Status",
                    OldValue = CustomerStatus.RESTRICTED.ToString(),
                    NewValue = CustomerStatus.ACTIVE.ToString(),
                    Reason = "KYC_APPROVED",
                    Actor = "SYSTEM",
                    ActorType = ActorType.SYSTEM,
                    CreatedAt = now
                });

                var statusChangedEvent = new CustomerStatusChangedEvent(
                    CustomerId: customer.Id,
                    UserId: customer.UserId,
                    Type: customer.Type,
                    OldStatus: CustomerStatus.RESTRICTED,
                    NewStatus: CustomerStatus.ACTIVE,
                    KycStatus: customer.KycStatus,
                    ReasonCode: StatusReason.KYC_APPROVED,
                    ChangedAt: now
                );
                await eventBus.PublishAsync("CRM", statusChangedEvent, ct);
            }
        }

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "CRM", ProcessedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class KycRejectedHandler(CrmDbContext db, IClock clock)
    : IIntegrationEventHandler<KycRejectedEvent>
{
    public async Task HandleAsync(Guid eventId, KycRejectedEvent @event, CancellationToken ct = default)
    {
        var alreadyProcessed = await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "CRM", ct);
        if (alreadyProcessed) return;

        var customer = await db.Customers.FindAsync([@event.CustomerId], ct);
        if (customer is not null)
        {
            customer.KycStatus = KycStatus.REJECTED;
            if (customer.Status == CustomerStatus.ONBOARDING)
            {
                customer.Status = CustomerStatus.PROSPECT;
            }
            customer.UpdatedAt = clock.UtcNow;
        }

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "CRM", ProcessedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class KycExpiredHandler(CrmDbContext db, IClock clock, IEventBus eventBus)
    : IIntegrationEventHandler<KycExpiredEvent>
{
    public async Task HandleAsync(Guid eventId, KycExpiredEvent @event, CancellationToken ct = default)
    {
        var alreadyProcessed = await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "CRM", ct);
        if (alreadyProcessed) return;

        var customer = await db.Customers.FindAsync([@event.CustomerId], ct);
        if (customer is not null)
        {
            var now = clock.UtcNow;
            customer.KycStatus = KycStatus.EXPIRED;
            customer.UpdatedAt = now;

            if (customer.Status == CustomerStatus.ACTIVE)
            {
                var oldStatus = customer.Status;
                customer.Status = CustomerStatus.RESTRICTED;
                customer.StatusReason = StatusReason.KYC_EXPIRED;
                customer.Version++;

                db.CustomerChangeLogs.Add(new CustomerChangeLog
                {
                    CustomerId = customer.Id,
                    ChangeType = ChangeType.STATUS,
                    Field = "Status",
                    OldValue = oldStatus.ToString(),
                    NewValue = CustomerStatus.RESTRICTED.ToString(),
                    Reason = "KYC_EXPIRED",
                    Actor = "SYSTEM",
                    ActorType = ActorType.SYSTEM,
                    CreatedAt = now
                });

                var statusChangedEvent = new CustomerStatusChangedEvent(
                    CustomerId: customer.Id,
                    UserId: customer.UserId,
                    Type: customer.Type,
                    OldStatus: oldStatus,
                    NewStatus: CustomerStatus.RESTRICTED,
                    KycStatus: customer.KycStatus,
                    ReasonCode: StatusReason.KYC_EXPIRED,
                    ChangedAt: now
                );
                await eventBus.PublishAsync("CRM", statusChangedEvent, ct);
            }
            else if (customer.Status == CustomerStatus.ONBOARDING)
            {
                customer.Status = CustomerStatus.PROSPECT;
            }
        }

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "CRM", ProcessedAt = clock.UtcNow });
        await db.SaveChangesAsync(ct);
    }
}


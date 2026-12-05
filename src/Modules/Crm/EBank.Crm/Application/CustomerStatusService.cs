using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Crm.Domain;
using EBank.Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Crm.Application;

public sealed record CustomerStatusActionRequest(
    string Action,
    StatusReason ReasonCode,
    string? Comment,
    long Version
);

public sealed class CustomerStatusService(
    CrmDbContext db,
    IClock clock,
    IEventBus eventBus)
{
    public async Task<Customer> ApplyStatusActionAsync(
        Guid customerId,
        CustomerStatusActionRequest request,
        string actor = "EMPLOYEE",
        CancellationToken ct = default)
    {
        var customer = await db.Customers.FindAsync([customerId], ct)
            ?? throw new EBankException("CUSTOMER_NOT_FOUND", "Customer was not found.", 404);

        if (customer.Version != request.Version)
        {
            throw new EBankException("VERSION_CONFLICT", "Customer profile was modified by another operation.", 409);
        }

        var oldStatus = customer.Status;
        var now = clock.UtcNow;
        var action = request.Action.Trim().ToUpperInvariant();

        switch (action)
        {
            case "RESTRICT":
                if (customer.Status != CustomerStatus.ACTIVE)
                    throw new EBankException("INVALID_STATUS_TRANSITION", $"Cannot restrict customer in {customer.Status} status.", 422);
                customer.Status = CustomerStatus.RESTRICTED;
                customer.StatusReason = request.ReasonCode;
                break;

            case "LIFT_RESTRICTION":
                if (customer.Status != CustomerStatus.RESTRICTED)
                    throw new EBankException("INVALID_STATUS_TRANSITION", "Customer is not currently restricted.", 422);
                customer.Status = CustomerStatus.ACTIVE;
                customer.StatusReason = null;
                break;

            case "BLOCK":
                if (customer.Status != CustomerStatus.ACTIVE && customer.Status != CustomerStatus.RESTRICTED)
                    throw new EBankException("INVALID_STATUS_TRANSITION", $"Cannot block customer in {customer.Status} status.", 422);
                customer.StatusBeforeBlock = customer.Status;
                customer.Status = CustomerStatus.BLOCKED;
                customer.StatusReason = request.ReasonCode;

                var userToBlock = await db.Users.FindAsync([customer.UserId], ct);
                if (userToBlock is not null)
                {
                    userToBlock.Status = UserStatus.BLOCKED;
                    userToBlock.UpdatedAt = now;
                }
                break;

            case "UNBLOCK":
                if (customer.Status != CustomerStatus.BLOCKED)
                    throw new EBankException("INVALID_STATUS_TRANSITION", "Customer is not currently blocked.", 422);
                customer.Status = customer.StatusBeforeBlock ?? CustomerStatus.ACTIVE;
                customer.StatusBeforeBlock = null;
                customer.StatusReason = null;

                var userToUnblock = await db.Users.FindAsync([customer.UserId], ct);
                if (userToUnblock is not null)
                {
                    userToUnblock.Status = UserStatus.ACTIVE;
                    userToUnblock.UpdatedAt = now;
                }
                break;

            case "CLOSE":
                if (customer.Status == CustomerStatus.ONBOARDING)
                    throw new EBankException("INVALID_STATUS_TRANSITION", "Cannot close customer during onboarding.", 422);
                customer.Status = CustomerStatus.CLOSED;
                customer.StatusReason = request.ReasonCode;
                customer.ClosedAt = now;

                var userToClose = await db.Users.FindAsync([customer.UserId], ct);
                if (userToClose is not null)
                {
                    userToClose.Status = UserStatus.BLOCKED;
                    userToClose.UpdatedAt = now;
                }
                break;

            case "ACTIVATE":
                customer.Status = CustomerStatus.ACTIVE;
                customer.StatusReason = null;
                break;

            default:
                throw new EBankException("VALIDATION_ERROR", $"Unknown status action: {request.Action}", 400);
        }

        customer.Version++;
        customer.UpdatedAt = now;

        var changeLog = new CustomerChangeLog
        {
            CustomerId = customer.Id,
            ChangeType = ChangeType.STATUS,
            Field = "Status",
            OldValue = oldStatus.ToString(),
            NewValue = customer.Status.ToString(),
            Reason = request.Comment ?? request.ReasonCode.ToString(),
            Actor = actor,
            ActorType = ActorType.EMPLOYEE,
            CreatedAt = now
        };
        db.CustomerChangeLogs.Add(changeLog);

        await db.SaveChangesAsync(ct);

        if (customer.Status == CustomerStatus.ACTIVE && (oldStatus == CustomerStatus.ONBOARDING || oldStatus == CustomerStatus.PROSPECT))
        {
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
        else
        {
            var statusChangedEvent = new CustomerStatusChangedEvent(
                CustomerId: customer.Id,
                UserId: customer.UserId,
                Type: customer.Type,
                OldStatus: oldStatus,
                NewStatus: customer.Status,
                KycStatus: customer.KycStatus,
                ReasonCode: request.ReasonCode,
                ChangedAt: now
            );
            await eventBus.PublishAsync("CRM", statusChangedEvent, ct);
        }

        return customer;
    }
}


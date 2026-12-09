using System.Text.Json;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using EBank.Kyc.Domain;
using EBank.Kyc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Kyc.Application;

/// <summary>
/// Spec §6.10.4: Consumes CUSTOMER_REGISTERED from CRM -> opens DRAFT ONBOARDING case and publishes KYC_CASE_OPENED.
/// </summary>
public sealed class CustomerRegisteredKycHandler(
    KycDbContext db,
    IClock clock,
    IEventBus eventBus) : IIntegrationEventHandler<CustomerRegisteredEvent>
{
    public async Task HandleAsync(Guid eventId, CustomerRegisteredEvent @event, CancellationToken ct = default)
    {
        if (await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "KYC", ct))
            return;

        var now = clock.UtcNow;
        var subjectType = @event.Type == CustomerType.LEGAL_ENTITY ? SubjectType.LEGAL_ENTITY : SubjectType.INDIVIDUAL;

        var snapshot = new SubjectSnapshot
        {
            CustomerId = @event.CustomerId,
            SourceEventId = eventId,
            Version = 1,
            SubjectType = subjectType,
            DisplayName = @event.DisplayName,
            RegistrationNumber = @event.RegistrationNumber,
            RegistrationCountry = @event.RegistrationCountry,
            ResidenceCountry = @event.RegistrationCountry ?? "LT",
            CreatedAt = now
        };
        db.SubjectSnapshots.Add(snapshot);

        var kycCase = new KycCase
        {
            CustomerId = @event.CustomerId,
            UserId = @event.UserId,
            SubjectType = subjectType,
            CaseType = CaseType.ONBOARDING,
            Status = CaseStatus.DRAFT,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.KycCases.Add(kycCase);

        db.AuditEvents.Add(new KycAuditEvent
        {
            CaseId = kycCase.Id,
            Actor = "SYSTEM",
            ActorType = KycActorType.SYSTEM,
            Action = "CASE_OPENED",
            OldValue = null,
            NewValue = CaseStatus.DRAFT.ToString(),
            OccurredAt = now
        });

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "KYC", ProcessedAt = now });
        await db.SaveChangesAsync(ct);

        await eventBus.PublishAsync("KYC", new KycCaseOpenedEvent(
            kycCase.Id, kycCase.CustomerId, kycCase.UserId, kycCase.CaseType, kycCase.DueDate), ct);
    }
}

/// <summary>
/// Spec §6.10.4: Consumes CUSTOMER_PROFILE_UPDATED from CRM -> stores new SubjectSnapshot version and parties.
/// </summary>
public sealed class CustomerProfileUpdatedKycHandler(
    KycDbContext db,
    IClock clock) : IIntegrationEventHandler<CustomerProfileUpdatedEvent>
{
    public async Task HandleAsync(Guid eventId, CustomerProfileUpdatedEvent @event, CancellationToken ct = default)
    {
        if (await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "KYC", ct))
            return;

        var now = clock.UtcNow;
        var prev = await db.SubjectSnapshots
            .Where(s => s.CustomerId == @event.CustomerId)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);

        var subjectType = @event.Type == CustomerType.LEGAL_ENTITY ? SubjectType.LEGAL_ENTITY : SubjectType.INDIVIDUAL;

        var snapshot = new SubjectSnapshot
        {
            CustomerId = @event.CustomerId,
            SourceEventId = eventId,
            Version = (prev?.Version ?? 0) + 1,
            SubjectType = subjectType,
            DisplayName = @event.DisplayName,
            PersonalCode = prev?.PersonalCode,
            DateOfBirth = prev?.DateOfBirth,
            Nationality = prev?.Nationality,
            ResidenceCountry = @event.Address?.Country ?? prev?.ResidenceCountry,
            RegistrationNumber = prev?.RegistrationNumber,
            RegistrationCountry = @event.Address?.Country ?? prev?.RegistrationCountry,
            AddressText = @event.Address is null
                ? prev?.AddressText
                : $"{@event.Address.Street}, {@event.Address.City}, {@event.Address.PostalCode}, {@event.Address.Country}",
            CreatedAt = now
        };
        db.SubjectSnapshots.Add(snapshot);

        foreach (var rep in @event.Representatives)
        {
            db.SnapshotParties.Add(new SnapshotParty
            {
                SnapshotId = snapshot.Id,
                Role = PartyRole.REPRESENTATIVE,
                PersonCustomerId = rep.PersonCustomerId,
                Name = rep.Name,
                PersonalCode = rep.PersonalCode,
                Country = snapshot.RegistrationCountry ?? "LT",
                ValidFrom = rep.ValidFrom,
                ValidTo = rep.ValidTo
            });
        }

        foreach (var owner in @event.Owners)
        {
            db.SnapshotParties.Add(new SnapshotParty
            {
                SnapshotId = snapshot.Id,
                Role = PartyRole.UBO,
                Name = owner.Name,
                PersonalCode = owner.PersonalCode,
                Country = owner.Country,
                SharePercent = owner.SharePercent
            });
        }

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "KYC", ProcessedAt = now });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Spec §6.10.4: Consumes CUSTOMER_STATUS_CHANGED from CRM -> when CLOSED, open cases become EXPIRED silently.
/// </summary>
public sealed class CustomerStatusChangedKycHandler(
    KycDbContext db,
    IClock clock) : IIntegrationEventHandler<CustomerStatusChangedEvent>
{
    public async Task HandleAsync(Guid eventId, CustomerStatusChangedEvent @event, CancellationToken ct = default)
    {
        if (await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "KYC", ct))
            return;

        var now = clock.UtcNow;
        if (@event.NewStatus == CustomerStatus.CLOSED)
        {
            var openCases = await db.KycCases
                .Where(c => c.CustomerId == @event.CustomerId &&
                            c.Status != CaseStatus.APPROVED &&
                            c.Status != CaseStatus.REJECTED &&
                            c.Status != CaseStatus.EXPIRED)
                .ToListAsync(ct);

            foreach (var c in openCases)
            {
                var old = c.Status;
                c.Status = CaseStatus.EXPIRED;
                c.UpdatedAt = now;
                db.AuditEvents.Add(new KycAuditEvent
                {
                    CaseId = c.Id,
                    Actor = "SYSTEM",
                    ActorType = KycActorType.SYSTEM,
                    Action = "EXPIRED_CUSTOMER_CLOSED",
                    OldValue = old.ToString(),
                    NewValue = CaseStatus.EXPIRED.ToString(),
                    OccurredAt = now
                });
            }
        }

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "KYC", ProcessedAt = now });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Spec §6.10.4 / KYC-03: Consumes SCREENING_COMPLETED from AML, records SANCTIONS and PEP checks,
/// and triggers risk scoring + automatic approval or manual review escalation.
/// </summary>
public sealed class ScreeningCompletedKycHandler(
    KycDbContext db,
    KycCaseService caseService,
    IClock clock) : IIntegrationEventHandler<ScreeningCompletedEvent>
{
    public async Task HandleAsync(Guid eventId, ScreeningCompletedEvent @event, CancellationToken ct = default)
    {
        if (await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "KYC", ct))
            return;

        var now = clock.UtcNow;
        var extRef = @event.ScreeningId.ToString();

        var placeholder = await db.VerificationChecks
            .FirstOrDefaultAsync(c => c.ExternalRef == extRef && c.Type == CheckType.SANCTIONS, ct);

        Guid? affectedCaseId = placeholder?.CaseId;
        if (affectedCaseId is null)
        {
            var openCase = await db.KycCases
                .Where(c => c.CustomerId == @event.CustomerId && c.Status == CaseStatus.CHECKS_IN_PROGRESS)
                .OrderByDescending(c => c.CreatedAt)
                .FirstOrDefaultAsync(ct);
            affectedCaseId = openCase?.Id;
        }

        if (affectedCaseId.HasValue)
        {
            var sanctionsMatches = @event.MatchDetails.Where(m => m.ListType == WatchlistType.SANCTIONS).ToList();
            var pepMatches = @event.MatchDetails.Where(m => m.ListType == WatchlistType.PEP).ToList();

            var sanctionsResult = sanctionsMatches.Count > 0 ? CheckResult.HIT : CheckResult.PASS;
            var pepResult = pepMatches.Count > 0 ? CheckResult.HIT : CheckResult.PASS;

            // If Result is HIT with empty details, default to SANCTIONS HIT conservatively
            if (@event.Result == ScreeningResult.HIT && sanctionsMatches.Count == 0 && pepMatches.Count == 0)
            {
                sanctionsResult = CheckResult.HIT;
            }

            if (placeholder is not null)
            {
                placeholder.Result = sanctionsResult;
                placeholder.DetailsJson = JsonSerializer.Serialize(sanctionsMatches);
            }
            else
            {
                db.VerificationChecks.Add(new VerificationCheck
                {
                    CaseId = affectedCaseId.Value,
                    Type = CheckType.SANCTIONS,
                    Result = sanctionsResult,
                    ExternalRef = extRef,
                    DetailsJson = JsonSerializer.Serialize(sanctionsMatches),
                    CreatedAt = now
                });
            }

            db.VerificationChecks.Add(new VerificationCheck
            {
                CaseId = affectedCaseId.Value,
                PartyId = placeholder?.PartyId,
                Type = CheckType.PEP,
                Result = pepResult,
                ExternalRef = extRef,
                DetailsJson = JsonSerializer.Serialize(pepMatches),
                CreatedAt = now
            });
        }

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "KYC", ProcessedAt = now });
        await db.SaveChangesAsync(ct);

        if (affectedCaseId.HasValue)
        {
            await caseService.EvaluateChecksAndDecideAsync(affectedCaseId.Value, ct);
        }
    }
}

/// <summary>
/// Spec §6.10.4 / KYC-07 / K-BR-12: Consumes SENSITIVE_DATA_CHANGED from CRM.
/// Opens a CHANGE_REVIEW case with required documents based on changed field groups,
/// or attaches to an existing open case if one already exists.
/// </summary>
public sealed class SensitiveDataChangedKycHandler(
    KycDbContext db,
    IClock clock,
    IEventBus eventBus) : IIntegrationEventHandler<SensitiveDataChangedEvent>
{
    public async Task HandleAsync(Guid eventId, SensitiveDataChangedEvent @event, CancellationToken ct = default)
    {
        if (await db.Inbox.AnyAsync(i => i.EventId == eventId && i.ConsumerModule == "KYC", ct))
            return;

        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var openCase = await db.KycCases
            .Where(c => c.CustomerId == @event.CustomerId
                        && c.Status != CaseStatus.APPROVED
                        && c.Status != CaseStatus.REJECTED
                        && c.Status != CaseStatus.EXPIRED)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (openCase is not null)
        {
            // K-BR-12: If a case is already open, attach the new snapshot to it instead of opening a second case.
            openCase.UpdatedAt = now;
            db.AuditEvents.Add(new KycAuditEvent
            {
                CaseId = openCase.Id,
                Actor = "SYSTEM",
                ActorType = KycActorType.SYSTEM,
                Action = "SENSITIVE_DATA_ATTACHED_TO_OPEN_CASE",
                OldValue = null,
                NewValue = string.Join(",", @event.FieldGroups),
                OccurredAt = now
            });
            db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "KYC", ProcessedAt = now });
            await db.SaveChangesAsync(ct);
            return;
        }

        var requiredDocs = new HashSet<DocType>();
        foreach (var group in @event.FieldGroups)
        {
            switch (group)
            {
                case SensitiveFieldGroup.NAME:
                case SensitiveFieldGroup.PERSONAL_CODE:
                case SensitiveFieldGroup.DATE_OF_BIRTH:
                    requiredDocs.Add(DocType.PASSPORT);
                    break;
                case SensitiveFieldGroup.ADDRESS:
                    requiredDocs.Add(DocType.PROOF_OF_ADDRESS);
                    break;
                case SensitiveFieldGroup.STRUCTURE:
                    requiredDocs.Add(DocType.UBO_DECLARATION);
                    requiredDocs.Add(DocType.REGISTRY_EXTRACT);
                    break;
                case SensitiveFieldGroup.NATIONALITY:
                    requiredDocs.Add(DocType.PASSPORT);
                    break;
            }
        }
        if (requiredDocs.Count == 0)
            requiredDocs.Add(DocType.PROOF_OF_ADDRESS);

        var snapshot = await db.SubjectSnapshots
            .Where(s => s.CustomerId == @event.CustomerId)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);

        var dueDate = today.AddDays(30);
        var dueAt = now.AddDays(30);
        var docList = requiredDocs.ToList();

        var changeCase = new KycCase
        {
            CustomerId = @event.CustomerId,
            UserId = @event.UserId,
            SubjectType = snapshot?.SubjectType ?? SubjectType.INDIVIDUAL,
            CaseType = CaseType.CHANGE_REVIEW,
            Status = CaseStatus.PENDING_CUSTOMER,
            DueDate = dueDate,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.KycCases.Add(changeCase);

        var infoReq = new InformationRequest
        {
            CaseId = changeCase.Id,
            DocumentTypesCsv = string.Join(",", docList),
            Message = $"Sensitive profile data changed ({string.Join(", ", @event.FieldGroups)}). Please upload updated documents.",
            DueAt = dueAt,
            Status = InfoRequestStatus.OPEN,
            CreatedAt = now
        };
        db.InformationRequests.Add(infoReq);

        db.AuditEvents.Add(new KycAuditEvent
        {
            CaseId = changeCase.Id,
            Actor = "SYSTEM",
            ActorType = KycActorType.SYSTEM,
            Action = "CHANGE_REVIEW_OPENED",
            OldValue = null,
            NewValue = string.Join(",", @event.FieldGroups),
            OccurredAt = now
        });

        db.Inbox.Add(new InboxMessage { EventId = eventId, ConsumerModule = "KYC", ProcessedAt = now });
        await db.SaveChangesAsync(ct);

        await eventBus.PublishAsync("KYC", new KycCaseOpenedEvent(
            changeCase.Id, changeCase.CustomerId, changeCase.UserId,
            changeCase.CaseType, changeCase.DueDate), ct);

        await eventBus.PublishAsync("KYC", new KycInfoRequestedEvent(
            changeCase.Id, changeCase.CustomerId, changeCase.UserId,
            infoReq.Id, docList, dueAt, Reminder: false), ct);
    }
}

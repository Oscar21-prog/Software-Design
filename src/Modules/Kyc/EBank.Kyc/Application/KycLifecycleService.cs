using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using EBank.Kyc.Domain;
using EBank.Kyc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Kyc.Application;

public sealed record KycDailyJobSummary(
    int PeriodicCasesOpened,
    int RemindersSent,
    int CasesExpired
);

/// <summary>
/// KYC-06 & KYC-07: Periodic review opening (K-BR-10), document expiry handling,
/// 7-day information-request reminders, and case expiration (K-BR-11).
/// Designed to be triggered by the 02:00 Europe/Vilnius daily job or directly in tests.
/// </summary>
public sealed class KycLifecycleService(
    KycDbContext db,
    IClock clock,
    IEventBus eventBus)
{
    public async Task<KycDailyJobSummary> RunDailyReviewAndExpiryJobAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var remindersSent = 0;
        var casesExpired = 0;
        var periodicOpened = 0;

        // 1. K-BR-11: Information requests on PENDING_CUSTOMER cases -> 7-day reminder & expiry after dueAt
        var pendingCases = await db.KycCases
            .Where(c => c.Status == CaseStatus.PENDING_CUSTOMER)
            .ToListAsync(ct);

        foreach (var kycCase in pendingCases)
        {
            var openReq = await db.InformationRequests
                .Where(r => r.CaseId == kycCase.Id && r.Status == InfoRequestStatus.OPEN)
                .OrderByDescending(r => r.CreatedAt)
                .FirstOrDefaultAsync(ct);

            if (openReq is null) continue;

            if (now > openReq.DueAt)
            {
                openReq.Status = InfoRequestStatus.EXPIRED;
                kycCase.Status = CaseStatus.EXPIRED;
                kycCase.Version++;
                kycCase.UpdatedAt = now;

                db.AuditEvents.Add(new KycAuditEvent
                {
                    CaseId = kycCase.Id,
                    Actor = "SYSTEM",
                    ActorType = KycActorType.SYSTEM,
                    Action = "CASE_EXPIRED_INFO_REQUEST",
                    OldValue = CaseStatus.PENDING_CUSTOMER.ToString(),
                    NewValue = CaseStatus.EXPIRED.ToString(),
                    OccurredAt = now
                });

                await db.SaveChangesAsync(ct);
                await eventBus.PublishAsync("KYC", new KycExpiredEvent(
                    kycCase.Id, kycCase.CustomerId, kycCase.UserId, kycCase.CaseType, now), ct);
                casesExpired++;
            }
            else if (openReq.RemindedAt is null && now >= openReq.DueAt.AddDays(-7))
            {
                openReq.RemindedAt = now;
                var docTypes = ParseDocTypes(openReq.DocumentTypesCsv);

                db.AuditEvents.Add(new KycAuditEvent
                {
                    CaseId = kycCase.Id,
                    Actor = "SYSTEM",
                    ActorType = KycActorType.SYSTEM,
                    Action = "INFO_REQUEST_REMINDER_SENT",
                    OldValue = null,
                    NewValue = openReq.Id.ToString(),
                    OccurredAt = now
                });

                await db.SaveChangesAsync(ct);
                await eventBus.PublishAsync("KYC", new KycInfoRequestedEvent(
                    kycCase.Id, kycCase.CustomerId, kycCase.UserId,
                    openReq.Id, docTypes, openReq.DueAt, Reminder: true), ct);
                remindersSent++;
            }
        }

        // 2. K-BR-10: Expire PERIODIC_REVIEW / CHANGE_REVIEW cases not APPROVED 30 days after DueDate
        var overdueReviewCases = await db.KycCases
            .Where(c => (c.CaseType == CaseType.PERIODIC_REVIEW || c.CaseType == CaseType.CHANGE_REVIEW)
                        && c.Status != CaseStatus.APPROVED
                        && c.Status != CaseStatus.REJECTED
                        && c.Status != CaseStatus.EXPIRED
                        && c.DueDate != null)
            .ToListAsync(ct);

        foreach (var reviewCase in overdueReviewCases)
        {
            if (today > reviewCase.DueDate!.Value.AddDays(30))
            {
                var oldStatus = reviewCase.Status;
                reviewCase.Status = CaseStatus.EXPIRED;
                reviewCase.Version++;
                reviewCase.UpdatedAt = now;

                var openReqs = await db.InformationRequests
                    .Where(r => r.CaseId == reviewCase.Id && r.Status == InfoRequestStatus.OPEN)
                    .ToListAsync(ct);
                foreach (var r in openReqs)
                    r.Status = InfoRequestStatus.EXPIRED;

                db.AuditEvents.Add(new KycAuditEvent
                {
                    CaseId = reviewCase.Id,
                    Actor = "SYSTEM",
                    ActorType = KycActorType.SYSTEM,
                    Action = "REVIEW_CASE_EXPIRED",
                    OldValue = oldStatus.ToString(),
                    NewValue = CaseStatus.EXPIRED.ToString(),
                    OccurredAt = now
                });

                await db.SaveChangesAsync(ct);
                await eventBus.PublishAsync("KYC", new KycExpiredEvent(
                    reviewCase.Id, reviewCase.CustomerId, reviewCase.UserId, reviewCase.CaseType, now), ct);
                casesExpired++;
            }
        }

        // 3. K-BR-10: Open PERIODIC_REVIEW 30 days before earlier of nextReviewDate and identity document expiry
        var approvedCases = await db.KycCases
            .Where(c => c.Status == CaseStatus.APPROVED && c.NextReviewDate != null)
            .ToListAsync(ct);

        var latestApprovedByCustomer = approvedCases
            .GroupBy(c => c.CustomerId)
            .Select(g => g.OrderByDescending(c => c.UpdatedAt).First())
            .ToList();

        foreach (var approved in latestApprovedByCustomer)
        {
            var hasOpenCase = await db.KycCases.AnyAsync(c =>
                c.CustomerId == approved.CustomerId &&
                c.Status != CaseStatus.APPROVED &&
                c.Status != CaseStatus.REJECTED &&
                c.Status != CaseStatus.EXPIRED, ct);
            if (hasOpenCase) continue;

            var earliestDocExpiry = await db.Documents
                .Where(d => d.CaseId == approved.Id
                            && d.Status == DocStatus.VERIFIED
                            && d.ExpiresOn != null
                            && (d.Type == DocType.PASSPORT || d.Type == DocType.ID_CARD || d.Type == DocType.RESIDENCE_PERMIT))
                .OrderBy(d => d.ExpiresOn)
                .Select(d => d.ExpiresOn)
                .FirstOrDefaultAsync(ct);

            var reviewDueDate = approved.NextReviewDate!.Value;
            if (earliestDocExpiry.HasValue && earliestDocExpiry.Value < reviewDueDate)
            {
                reviewDueDate = earliestDocExpiry.Value;
            }

            if (today >= reviewDueDate.AddDays(-30))
            {
                var docTypes = earliestDocExpiry.HasValue && earliestDocExpiry.Value <= reviewDueDate
                    ? new List<DocType> { DocType.PASSPORT, DocType.SELFIE }
                    : approved.SubjectType == SubjectType.LEGAL_ENTITY
                        ? new List<DocType> { DocType.REGISTRY_EXTRACT, DocType.UBO_DECLARATION }
                        : new List<DocType> { DocType.PROOF_OF_ADDRESS };

                var periodicCase = new KycCase
                {
                    CustomerId = approved.CustomerId,
                    UserId = approved.UserId,
                    SubjectType = approved.SubjectType,
                    CaseType = CaseType.PERIODIC_REVIEW,
                    Status = CaseStatus.PENDING_CUSTOMER,
                    DueDate = reviewDueDate,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.KycCases.Add(periodicCase);

                var dueAt = new DateTimeOffset(reviewDueDate.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
                var infoReq = new InformationRequest
                {
                    CaseId = periodicCase.Id,
                    DocumentTypesCsv = string.Join(",", docTypes),
                    Message = "Periodic KYC review is due. Please confirm your data or upload the requested documents.",
                    DueAt = dueAt,
                    Status = InfoRequestStatus.OPEN,
                    CreatedAt = now
                };
                db.InformationRequests.Add(infoReq);

                db.AuditEvents.Add(new KycAuditEvent
                {
                    CaseId = periodicCase.Id,
                    Actor = "SYSTEM",
                    ActorType = KycActorType.SYSTEM,
                    Action = "PERIODIC_REVIEW_OPENED",
                    OldValue = null,
                    NewValue = $"DueDate={reviewDueDate:yyyy-MM-dd}",
                    OccurredAt = now
                });

                await db.SaveChangesAsync(ct);

                await eventBus.PublishAsync("KYC", new KycCaseOpenedEvent(
                    periodicCase.Id, periodicCase.CustomerId, periodicCase.UserId,
                    periodicCase.CaseType, periodicCase.DueDate), ct);

                await eventBus.PublishAsync("KYC", new KycInfoRequestedEvent(
                    periodicCase.Id, periodicCase.CustomerId, periodicCase.UserId,
                    infoReq.Id, docTypes, dueAt, Reminder: false), ct);

                periodicOpened++;
            }
        }

        return new KycDailyJobSummary(periodicOpened, remindersSent, casesExpired);
    }

    private static IReadOnlyList<DocType> ParseDocTypes(string csv)
    {
        var list = new List<DocType>();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<DocType>(part, ignoreCase: true, out var dt))
                list.Add(dt);
        }
        return list.Count > 0 ? list : [DocType.PROOF_OF_ADDRESS];
    }
}

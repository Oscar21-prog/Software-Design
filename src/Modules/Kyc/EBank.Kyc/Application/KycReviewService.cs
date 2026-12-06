using System.Text;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using EBank.Kyc.Domain;
using EBank.Kyc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Kyc.Application;

public sealed record ClearHitRequest(string Comment, long Version);

public sealed record SubmitDecisionRequest(
    Decision Decision,
    string? Comment,
    RejectReason? ReasonCode,
    IReadOnlyList<DocType>? DocumentTypes,
    DateTimeOffset? DueAt,
    long Version
);

public sealed record KycCaseDetailsResponse(
    KycCase Case,
    SubjectSnapshot? Snapshot,
    IReadOnlyList<SnapshotParty> Parties,
    IReadOnlyList<VerificationCheck> Checks,
    IReadOnlyList<DocumentMetadataResponse> Documents,
    RiskScoreResult RiskBreakdown,
    IReadOnlyList<ReviewDecision> Decisions,
    IReadOnlyList<InformationRequest> Requests
);

public sealed record SubmitDecisionResponse(
    ReviewDecision Decision,
    CaseStatus NewStatus,
    long Version
);

/// <summary>
/// KYC-05 & KYC-09: Back-office manual review queue, four-eyes approval (K-BR-07),
/// HIT clearing (K-BR-04, K-BR-08), audited document preview, and append-only audit export.
/// </summary>
public sealed class KycReviewService(
    KycDbContext db,
    IClock clock,
    IEventBus eventBus)
{
    public async Task<(IReadOnlyList<KycCase> Items, int TotalCount)> GetQueueAsync(
        CaseStatus? status = null,
        RiskLevel? riskLevel = null,
        CaseType? type = null,
        SubjectType? subjectType = null,
        string? query = null,
        int page = 1,
        int size = 50,
        CancellationToken ct = default)
    {
        size = Math.Clamp(size, 1, 50);
        page = Math.Max(page, 1);

        var q = db.KycCases.AsQueryable();
        if (status.HasValue) q = q.Where(c => c.Status == status.Value);
        if (riskLevel.HasValue) q = q.Where(c => c.RiskLevel == riskLevel.Value);
        if (type.HasValue) q = q.Where(c => c.CaseType == type.Value);
        if (subjectType.HasValue) q = q.Where(c => c.SubjectType == subjectType.Value);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToLowerInvariant();
            var matchingCustomerIds = await db.SubjectSnapshots
                .Where(s => s.DisplayName.ToLower().Contains(term)
                            || (s.PersonalCode != null && s.PersonalCode.ToLower().Contains(term))
                            || (s.RegistrationNumber != null && s.RegistrationNumber.ToLower().Contains(term)))
                .Select(s => s.CustomerId)
                .Distinct()
                .ToListAsync(ct);

            q = q.Where(c => matchingCustomerIds.Contains(c.CustomerId) || c.Id.ToString().ToLower().Contains(term));
        }

        var total = await q.CountAsync(ct);
        var items = await q
            .OrderBy(c => c.CreatedAt) // oldest first (K-W2.3)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<KycCaseDetailsResponse> GetCaseDetailsAsync(Guid caseId, Guid officerId, CancellationToken ct = default)
    {
        var kycCase = await db.KycCases.FindAsync([caseId], ct)
            ?? throw new EBankException("CASE_NOT_FOUND", "KYC case not found.", 404);

        var now = clock.UtcNow;
        if (kycCase.AssignedOfficerId is null && kycCase.Status is CaseStatus.MANUAL_REVIEW or CaseStatus.AWAITING_SECOND_APPROVAL)
        {
            kycCase.AssignedOfficerId = officerId;
            kycCase.UpdatedAt = now;
            AddAudit(kycCase.Id, officerId.ToString(), KycActorType.EMPLOYEE, "CASE_ASSIGNED", null, officerId.ToString(), now);
            await db.SaveChangesAsync(ct);
        }

        var snapshot = await db.SubjectSnapshots
            .Where(s => s.CustomerId == kycCase.CustomerId)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);

        var parties = snapshot is null
            ? []
            : await db.SnapshotParties.Where(p => p.SnapshotId == snapshot.Id).ToListAsync(ct);

        var checks = await db.VerificationChecks.Where(c => c.CaseId == caseId).ToListAsync(ct);
        var docs = await db.Documents
            .Where(d => d.CaseId == caseId)
            .Select(d => new DocumentMetadataResponse(
                d.Id, d.Type, d.FileName, d.ContentType, d.SizeBytes,
                d.Status, d.ExpiresOn, d.RejectionReason, d.UploadedAt))
            .ToListAsync(ct);
        var decisions = await db.ReviewDecisions.Where(d => d.CaseId == caseId).OrderBy(d => d.DecidedAt).ToListAsync(ct);
        var requests = await db.InformationRequests.Where(r => r.CaseId == caseId).OrderByDescending(r => r.CreatedAt).ToListAsync(ct);

        var riskBreakdown = RiskScoringEngine.Calculate(kycCase, snapshot, parties, checks);

        return new KycCaseDetailsResponse(kycCase, snapshot, parties, checks, docs, riskBreakdown, decisions, requests);
    }

    public async Task<(byte[] Content, string ContentType, string FileName)> GetDocumentContentAsync(
        Guid caseId,
        Guid documentId,
        Guid officerId,
        CancellationToken ct = default)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId && d.CaseId == caseId, ct)
            ?? throw new EBankException("CASE_NOT_FOUND", "Document not found.", 404);

        // KYC-09 / §6.7: Every document view is audited.
        AddAudit(caseId, officerId.ToString(), KycActorType.EMPLOYEE, "DOCUMENT_VIEWED", null, $"{doc.Type}:{doc.Id}", clock.UtcNow);
        await db.SaveChangesAsync(ct);

        var bytes = Convert.FromBase64String(doc.ContentBase64);
        return (bytes, doc.ContentType, doc.FileName);
    }

    public async Task<VerificationCheck> ClearHitAsync(
        Guid caseId,
        Guid checkId,
        Guid officerId,
        ClearHitRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Comment) || request.Comment.Trim().Length > 1000)
            throw new EBankException("COMMENT_REQUIRED", "A comment of 1-1000 characters is required to clear a HIT.", 422);

        var kycCase = await db.KycCases.FindAsync([caseId], ct)
            ?? throw new EBankException("CASE_NOT_FOUND", "KYC case not found.", 404);

        if (kycCase.Version != request.Version)
            throw new EBankException("VERSION_CONFLICT", "Case was modified concurrently.", 409);

        var check = await db.VerificationChecks.FirstOrDefaultAsync(c => c.Id == checkId && c.CaseId == caseId, ct)
            ?? throw new EBankException("CASE_NOT_FOUND", "Verification check not found.", 404);

        if (check.Result != CheckResult.HIT)
            throw new EBankException("VALIDATION_ERROR", "Only HIT checks can be cleared.", 400);

        var now = clock.UtcNow;
        check.ClearedById = officerId;
        check.ClearComment = request.Comment.Trim();
        check.ClearedAt = now;

        // Recalculate risk score after clearing HIT (Flow 3 step 3)
        var snapshot = await db.SubjectSnapshots
            .Where(s => s.CustomerId == kycCase.CustomerId)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);
        var parties = snapshot is null
            ? []
            : await db.SnapshotParties.Where(p => p.SnapshotId == snapshot.Id).ToListAsync(ct);
        var allChecks = await db.VerificationChecks.Where(c => c.CaseId == caseId).ToListAsync(ct);

        var score = RiskScoringEngine.Calculate(kycCase, snapshot, parties, allChecks);
        kycCase.RiskScore = score.TotalScore;
        kycCase.RiskLevel = score.Level;
        kycCase.Version++;
        kycCase.UpdatedAt = now;

        AddAudit(caseId, officerId.ToString(), KycActorType.EMPLOYEE, "HIT_CLEARED",
            $"{check.Type}:HIT", $"CLEARED ({request.Comment.Trim()})", now);
        await db.SaveChangesAsync(ct);

        return check;
    }

    public async Task<SubmitDecisionResponse> SubmitDecisionAsync(
        Guid caseId,
        Guid officerId,
        SubmitDecisionRequest request,
        CancellationToken ct = default)
    {
        var kycCase = await db.KycCases.FindAsync([caseId], ct)
            ?? throw new EBankException("CASE_NOT_FOUND", "KYC case not found.", 404);

        if (kycCase.Status is not (CaseStatus.MANUAL_REVIEW or CaseStatus.AWAITING_SECOND_APPROVAL))
            throw new EBankException("VALIDATION_ERROR", $"Cannot decide on a case in {kycCase.Status} status.", 400);

        // Alt 3B: Optimistic locking
        if (kycCase.Version != request.Version)
            throw new EBankException("VERSION_CONFLICT", "Case was modified by another officer.", 409);

        var now = clock.UtcNow;
        var oldStatus = kycCase.Status;

        if (request.Decision is Decision.REJECT or Decision.REQUEST_INFO)
        {
            // K-BR-08: Comment 1-1000 chars required
            if (string.IsNullOrWhiteSpace(request.Comment) || request.Comment.Trim().Length > 1000)
                throw new EBankException("COMMENT_REQUIRED", "A comment of 1-1000 characters is required.", 422);
        }

        if (request.Decision == Decision.APPROVE)
        {
            // K-BR-08: A case with an uncleared SANCTIONS HIT cannot be approved.
            var hasUnclearedSanctions = await db.VerificationChecks.AnyAsync(
                c => c.CaseId == caseId && c.Type == CheckType.SANCTIONS && c.Result == CheckResult.HIT && c.ClearedById == null, ct);
            if (hasUnclearedSanctions)
                throw new EBankException("SANCTIONS_HIT_OPEN", "A case with an uncleared sanctions HIT cannot be approved.", 422);

            if (kycCase.RiskLevel == RiskLevel.HIGH)
            {
                // K-BR-07: Four-eyes principle
                var existingFirst = await db.ReviewDecisions
                    .Where(d => d.CaseId == caseId && d.Decision == Decision.APPROVE && d.ApprovalOrder == 1)
                    .OrderByDescending(d => d.DecidedAt)
                    .FirstOrDefaultAsync(ct);

                if (kycCase.Status == CaseStatus.MANUAL_REVIEW || existingFirst is null)
                {
                    var decision1 = new ReviewDecision
                    {
                        CaseId = caseId,
                        OfficerId = officerId,
                        Decision = Decision.APPROVE,
                        ApprovalOrder = 1,
                        Comment = request.Comment?.Trim(),
                        DecidedAt = now
                    };
                    db.ReviewDecisions.Add(decision1);

                    kycCase.Status = CaseStatus.AWAITING_SECOND_APPROVAL;
                    kycCase.Version++;
                    kycCase.UpdatedAt = now;

                    AddAudit(caseId, officerId.ToString(), KycActorType.EMPLOYEE, "FIRST_APPROVAL",
                        oldStatus.ToString(), kycCase.Status.ToString(), now);
                    await db.SaveChangesAsync(ct);

                    return new SubmitDecisionResponse(decision1, kycCase.Status, kycCase.Version);
                }
                else
                {
                    // Alt 3A / K-BR-07: Same officer cannot give approval 2
                    if (existingFirst.OfficerId == officerId)
                        throw new EBankException("SAME_OFFICER_APPROVAL", "The officer who gave approval 1 cannot give approval 2.", 403);

                    var decision2 = new ReviewDecision
                    {
                        CaseId = caseId,
                        OfficerId = officerId,
                        Decision = Decision.APPROVE,
                        ApprovalOrder = 2,
                        Comment = request.Comment?.Trim(),
                        DecidedAt = now
                    };
                    db.ReviewDecisions.Add(decision2);

                    var approvalDate = DateOnly.FromDateTime(now.UtcDateTime);
                    kycCase.Status = CaseStatus.APPROVED;
                    kycCase.NextReviewDate = RiskScoringEngine.ComputeNextReviewDate(approvalDate, kycCase.RiskLevel);
                    kycCase.Version++;
                    kycCase.UpdatedAt = now;

                    AddAudit(caseId, officerId.ToString(), KycActorType.EMPLOYEE, "SECOND_APPROVAL",
                        oldStatus.ToString(), kycCase.Status.ToString(), now);
                    await db.SaveChangesAsync(ct);

                    await eventBus.PublishAsync("KYC", new KycApprovedEvent(
                        kycCase.Id, kycCase.CustomerId, kycCase.UserId,
                        kycCase.CaseType, kycCase.RiskLevel, kycCase.NextReviewDate.Value), ct);

                    return new SubmitDecisionResponse(decision2, kycCase.Status, kycCase.Version);
                }
            }
            else
            {
                var decision = new ReviewDecision
                {
                    CaseId = caseId,
                    OfficerId = officerId,
                    Decision = Decision.APPROVE,
                    ApprovalOrder = 1,
                    Comment = request.Comment?.Trim(),
                    DecidedAt = now
                };
                db.ReviewDecisions.Add(decision);

                var approvalDate = DateOnly.FromDateTime(now.UtcDateTime);
                kycCase.Status = CaseStatus.APPROVED;
                kycCase.NextReviewDate = RiskScoringEngine.ComputeNextReviewDate(approvalDate, kycCase.RiskLevel);
                kycCase.Version++;
                kycCase.UpdatedAt = now;

                AddAudit(caseId, officerId.ToString(), KycActorType.EMPLOYEE, "APPROVED",
                    oldStatus.ToString(), kycCase.Status.ToString(), now);
                await db.SaveChangesAsync(ct);

                await eventBus.PublishAsync("KYC", new KycApprovedEvent(
                    kycCase.Id, kycCase.CustomerId, kycCase.UserId,
                    kycCase.CaseType, kycCase.RiskLevel, kycCase.NextReviewDate.Value), ct);

                return new SubmitDecisionResponse(decision, kycCase.Status, kycCase.Version);
            }
        }
        else if (request.Decision == Decision.REJECT)
        {
            var reason = request.ReasonCode ?? RejectReason.OTHER;
            var decision = new ReviewDecision
            {
                CaseId = caseId,
                OfficerId = officerId,
                Decision = Decision.REJECT,
                Comment = request.Comment!.Trim(),
                RejectReason = reason,
                DecidedAt = now
            };
            db.ReviewDecisions.Add(decision);

            kycCase.Status = CaseStatus.REJECTED;
            kycCase.Version++;
            kycCase.UpdatedAt = now;

            AddAudit(caseId, officerId.ToString(), KycActorType.EMPLOYEE, "REJECTED",
                oldStatus.ToString(), $"{CaseStatus.REJECTED}:{reason}", now);
            await db.SaveChangesAsync(ct);

            await eventBus.PublishAsync("KYC", new KycRejectedEvent(
                kycCase.Id, kycCase.CustomerId, kycCase.UserId, kycCase.CaseType, reason), ct);

            return new SubmitDecisionResponse(decision, kycCase.Status, kycCase.Version);
        }
        else // REQUEST_INFO
        {
            var docTypes = request.DocumentTypes is { Count: > 0 }
                ? request.DocumentTypes
                : [DocType.PROOF_OF_ADDRESS];
            var dueAt = request.DueAt ?? now.AddDays(30);

            var decision = new ReviewDecision
            {
                CaseId = caseId,
                OfficerId = officerId,
                Decision = Decision.REQUEST_INFO,
                Comment = request.Comment!.Trim(),
                DecidedAt = now
            };
            db.ReviewDecisions.Add(decision);

            var infoReq = new InformationRequest
            {
                CaseId = caseId,
                DocumentTypesCsv = string.Join(",", docTypes),
                Message = request.Comment!.Trim(),
                DueAt = dueAt,
                Status = InfoRequestStatus.OPEN,
                CreatedAt = now
            };
            db.InformationRequests.Add(infoReq);

            kycCase.Status = CaseStatus.PENDING_CUSTOMER;
            kycCase.Version++;
            kycCase.UpdatedAt = now;

            AddAudit(caseId, officerId.ToString(), KycActorType.EMPLOYEE, "INFO_REQUESTED",
                oldStatus.ToString(), kycCase.Status.ToString(), now);
            await db.SaveChangesAsync(ct);

            await eventBus.PublishAsync("KYC", new KycInfoRequestedEvent(
                kycCase.Id, kycCase.CustomerId, kycCase.UserId,
                infoReq.Id, docTypes, dueAt, Reminder: false), ct);

            return new SubmitDecisionResponse(decision, kycCase.Status, kycCase.Version);
        }
    }

    public async Task<IReadOnlyList<KycAuditEvent>> GetAuditTrailAsync(Guid caseId, CancellationToken ct = default)
    {
        var exists = await db.KycCases.AnyAsync(c => c.Id == caseId, ct);
        if (!exists)
            throw new EBankException("CASE_NOT_FOUND", "KYC case not found.", 404);

        return await db.AuditEvents
            .Where(a => a.CaseId == caseId)
            .OrderBy(a => a.OccurredAt)
            .ToListAsync(ct);
    }

    public async Task<byte[]> ExportAuditTrailPdfAsync(Guid caseId, CancellationToken ct = default)
    {
        var events = await GetAuditTrailAsync(caseId, ct);
        var sb = new StringBuilder();
        sb.AppendLine($"E-Bank KYC Audit Trail — Case {caseId}");
        sb.AppendLine($"Exported: {clock.UtcNow:O}");
        sb.AppendLine(new string('-', 60));
        foreach (var ev in events)
        {
            sb.AppendLine($"{ev.OccurredAt:O} | {ev.ActorType}:{ev.Actor} | {ev.Action} | {ev.OldValue} -> {ev.NewValue}");
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private void AddAudit(Guid caseId, string actor, KycActorType actorType, string action, string? oldValue, string? newValue, DateTimeOffset now)
    {
        db.AuditEvents.Add(new KycAuditEvent
        {
            CaseId = caseId,
            Actor = actor,
            ActorType = actorType,
            Action = action,
            OldValue = oldValue,
            NewValue = newValue,
            OccurredAt = now
        });
    }
}

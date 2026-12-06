using System.Security.Cryptography;
using System.Text.Json;
using EBank.BuildingBlocks.Errors;
using EBank.BuildingBlocks.Events;
using EBank.BuildingBlocks.Time;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using EBank.Kyc.Contracts.Providers;
using EBank.Kyc.Domain;
using EBank.Kyc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace EBank.Kyc.Application;

public sealed record CustomerKycCaseResponse(
    Guid Id,
    CaseType Type,
    CaseStatus Status,
    string Label,
    IReadOnlyList<DocType> RequiredDocuments,
    InformationRequest? OpenRequest
);

public sealed record DocumentMetadataResponse(
    Guid Id,
    DocType Type,
    string FileName,
    string ContentType,
    long SizeBytes,
    DocStatus Status,
    DateOnly? ExpiresOn,
    string? RejectionReason,
    DateTimeOffset UploadedAt
);

/// <summary>
/// KYC-01, KYC-02, KYC-03, KYC-04, KYC-08, KYC-09:
/// Customer-facing KYC case intake, document upload, IDV/registry orchestration,
/// AML screening request publishing, and automatic risk scoring / approval.
/// </summary>
public sealed class KycCaseService(
    KycDbContext db,
    IIdvProviderAdapter idvProvider,
    ICompanyRegistryAdapter registryProvider,
    IClock clock,
    IEventBus eventBus)
{
    private const long MaxFileSizeBytes = 10 * 1024 * 1024; // 10 MB (K-BR-02)
    private const int MaxFilesPerCase = 10; // K-BR-02

    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf", "image/jpeg", "image/jpg", "image/png"
    };

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".jpg", ".jpeg", ".png"
    };

    public async Task<CustomerKycCaseResponse> GetCurrentCaseAsync(Guid customerId, CancellationToken ct = default)
    {
        var kycCase = await db.KycCases
            .Where(c => c.CustomerId == customerId)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct)
            ?? throw new EBankException("CASE_NOT_FOUND", "No KYC case found for this customer.", 404);

        var openRequest = await db.InformationRequests
            .Where(r => r.CaseId == kycCase.Id && r.Status == InfoRequestStatus.OPEN)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync(ct);

        var requiredDocs = GetRequiredDocuments(kycCase.SubjectType);

        // K-BR-14: Customer never sees risk score, screening details, or SANCTIONS_MATCH.
        return new CustomerKycCaseResponse(
            kycCase.Id,
            kycCase.CaseType,
            kycCase.Status,
            kycCase.GetCustomerLabel(),
            requiredDocs,
            openRequest
        );
    }

    public async Task<KycCase> StartNewOnboardingCaseAsync(Guid customerId, Guid userId, CancellationToken ct = default)
    {
        var hasOpenCase = await db.KycCases.AnyAsync(c =>
            c.CustomerId == customerId &&
            c.Status != CaseStatus.APPROVED &&
            c.Status != CaseStatus.REJECTED &&
            c.Status != CaseStatus.EXPIRED, ct);

        if (hasOpenCase)
            throw new EBankException("VERSION_CONFLICT", "An open KYC case already exists for this customer.", 409);

        var latestSnapshot = await db.SubjectSnapshots
            .Where(s => s.CustomerId == customerId)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);

        var now = clock.UtcNow;
        var kycCase = new KycCase
        {
            CustomerId = customerId,
            UserId = userId,
            SubjectType = latestSnapshot?.SubjectType ?? SubjectType.INDIVIDUAL,
            CaseType = CaseType.ONBOARDING,
            Status = CaseStatus.DRAFT,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.KycCases.Add(kycCase);
        AddAudit(kycCase.Id, userId.ToString(), KycActorType.CUSTOMER, "CASE_OPENED", null, CaseStatus.DRAFT.ToString(), now);
        await db.SaveChangesAsync(ct);

        await eventBus.PublishAsync("KYC", new KycCaseOpenedEvent(
            kycCase.Id, kycCase.CustomerId, kycCase.UserId, kycCase.CaseType, kycCase.DueDate), ct);

        return kycCase;
    }

    public async Task<DocumentMetadataResponse> UploadDocumentAsync(
        Guid customerId,
        DocType docType,
        string fileName,
        string contentType,
        byte[] content,
        CancellationToken ct = default)
    {
        var kycCase = await GetOpenCaseOrThrowAsync(customerId, ct);
        if (kycCase.Status is not (CaseStatus.DRAFT or CaseStatus.PENDING_CUSTOMER))
            throw new EBankException("VALIDATION_ERROR", $"Cannot upload documents while case is in {kycCase.Status} status.", 400);

        // K-BR-02: PDF, JPG or PNG, max 10 MB, max 10 files per case.
        if (content.Length == 0 || content.Length > MaxFileSizeBytes)
            throw new EBankException("VALIDATION_ERROR", "File must be non-empty and at most 10 MB.", 400);

        var ext = Path.GetExtension(fileName);
        if (!AllowedContentTypes.Contains(contentType) && !AllowedExtensions.Contains(ext))
            throw new EBankException("VALIDATION_ERROR", "Only PDF, JPG, and PNG files are allowed.", 400);

        var existingCount = await db.Documents.CountAsync(d => d.CaseId == kycCase.Id, ct);
        if (existingCount >= MaxFilesPerCase)
            throw new EBankException("VALIDATION_ERROR", "Maximum of 10 files per KYC case reached.", 400);

        var now = clock.UtcNow;

        // K-BR-02: A new upload of the same type replaces the old document (status REJECTED, reason REPLACED).
        var previousDocs = await db.Documents
            .Where(d => d.CaseId == kycCase.Id && d.Type == docType && d.Status == DocStatus.UPLOADED)
            .ToListAsync(ct);
        foreach (var prev in previousDocs)
        {
            prev.Status = DocStatus.REJECTED;
            prev.RejectionReason = "REPLACED";
        }

        var sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        var doc = new Document
        {
            CaseId = kycCase.Id,
            Type = docType,
            FileName = fileName,
            ContentType = contentType,
            SizeBytes = content.Length,
            StorageRef = $"vault/kyc/{kycCase.Id}/{Guid.NewGuid():N}{ext}",
            Sha256 = sha256,
            ContentBase64 = Convert.ToBase64String(content),
            Status = DocStatus.UPLOADED,
            UploadedAt = now
        };

        db.Documents.Add(doc);
        AddAudit(kycCase.Id, customerId.ToString(), KycActorType.CUSTOMER, "DOCUMENT_UPLOADED", null, $"{docType}:{fileName}", now);
        await db.SaveChangesAsync(ct);

        return new DocumentMetadataResponse(
            doc.Id, doc.Type, doc.FileName, doc.ContentType, doc.SizeBytes,
            doc.Status, doc.ExpiresOn, doc.RejectionReason, doc.UploadedAt);
    }

    public async Task<IReadOnlyList<DocumentMetadataResponse>> GetCaseDocumentsAsync(Guid customerId, CancellationToken ct = default)
    {
        var kycCase = await GetOpenCaseOrThrowAsync(customerId, ct);
        return await db.Documents
            .Where(d => d.CaseId == kycCase.Id)
            .OrderByDescending(d => d.UploadedAt)
            .Select(d => new DocumentMetadataResponse(
                d.Id, d.Type, d.FileName, d.ContentType, d.SizeBytes,
                d.Status, d.ExpiresOn, d.RejectionReason, d.UploadedAt))
            .ToListAsync(ct);
    }

    public async Task<KycCase> SubmitCaseAsync(Guid customerId, CancellationToken ct = default)
    {
        var kycCase = await GetOpenCaseOrThrowAsync(customerId, ct);
        if (kycCase.Status is not (CaseStatus.DRAFT or CaseStatus.PENDING_CUSTOMER))
            throw new EBankException("VALIDATION_ERROR", $"Case cannot be submitted from {kycCase.Status} status.", 400);

        var activeDocs = await db.Documents
            .Where(d => d.CaseId == kycCase.Id && (d.Status == DocStatus.UPLOADED || d.Status == DocStatus.VERIFIED))
            .ToListAsync(ct);

        // K-BR-01: Check required documents
        if (kycCase.SubjectType == SubjectType.INDIVIDUAL)
        {
            var hasIdDoc = activeDocs.Any(d => d.Type is DocType.PASSPORT or DocType.ID_CARD or DocType.RESIDENCE_PERMIT);
            var hasSelfie = activeDocs.Any(d => d.Type == DocType.SELFIE);
            var hasPoa = activeDocs.Any(d => d.Type == DocType.PROOF_OF_ADDRESS);

            if (!hasIdDoc || !hasSelfie || !hasPoa)
                throw new EBankException("DOCUMENTS_MISSING", "Identity document, selfie, and proof of address are required.", 422);
        }
        else
        {
            var hasRegistry = activeDocs.Any(d => d.Type == DocType.REGISTRY_EXTRACT);
            var hasUbo = activeDocs.Any(d => d.Type == DocType.UBO_DECLARATION);
            if (!hasRegistry || !hasUbo)
                throw new EBankException("DOCUMENTS_MISSING", "Registry extract and UBO declaration are required for legal entities.", 422);
        }

        var latestSnapshot = await db.SubjectSnapshots
            .Where(s => s.CustomerId == customerId)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);

        var parties = latestSnapshot is null
            ? []
            : await db.SnapshotParties.Where(p => p.SnapshotId == latestSnapshot.Id).ToListAsync(ct);

        // Flow 2 step 2 / K-BR-01: For LEGAL_ENTITY, every active representative must have an APPROVED onboarding case.
        if (kycCase.SubjectType == SubjectType.LEGAL_ENTITY)
        {
            var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            var activeReps = parties.Where(p => p.Role == PartyRole.REPRESENTATIVE && (p.ValidTo == null || p.ValidTo >= today)).ToList();
            var unverifiedNames = new List<string>();
            foreach (var rep in activeReps)
            {
                var repApproved = rep.PersonCustomerId.HasValue && await db.KycCases.AnyAsync(c =>
                    c.CustomerId == rep.PersonCustomerId.Value &&
                    c.CaseType == CaseType.ONBOARDING &&
                    c.Status == CaseStatus.APPROVED, ct);
                if (!repApproved)
                    unverifiedNames.Add(rep.Name);
            }

            if (unverifiedNames.Count > 0)
            {
                throw new EBankException(
                    "REPRESENTATIVE_NOT_VERIFIED",
                    $"Active representatives without approved KYC: {string.Join(", ", unverifiedNames)}.",
                    422);
            }
        }

        var now = clock.UtcNow;
        var oldStatus = kycCase.Status;
        kycCase.Status = CaseStatus.CHECKS_IN_PROGRESS;
        kycCase.Version++;
        kycCase.UpdatedAt = now;

        // Mark open info requests fulfilled
        var openRequests = await db.InformationRequests
            .Where(r => r.CaseId == kycCase.Id && r.Status == InfoRequestStatus.OPEN)
            .ToListAsync(ct);
        foreach (var req in openRequests)
            req.Status = InfoRequestStatus.FULFILLED;

        AddAudit(kycCase.Id, customerId.ToString(), KycActorType.CUSTOMER, "CASE_SUBMITTED", oldStatus.ToString(), kycCase.Status.ToString(), now);
        await db.SaveChangesAsync(ct);

        if (kycCase.SubjectType == SubjectType.INDIVIDUAL)
        {
            await RunIndividualChecksAsync(kycCase, latestSnapshot, activeDocs, ct);
        }
        else
        {
            await RunLegalEntityChecksAsync(kycCase, latestSnapshot, parties, ct);
        }

        return kycCase;
    }

    private async Task RunIndividualChecksAsync(
        KycCase kycCase,
        SubjectSnapshot? snapshot,
        List<Document> activeDocs,
        CancellationToken ct)
    {
        var now = clock.UtcNow;
        var idDoc = activeDocs.First(d => d.Type is DocType.PASSPORT or DocType.ID_CARD or DocType.RESIDENCE_PERMIT);
        var selfie = activeDocs.First(d => d.Type == DocType.SELFIE);

        kycCase.IdvAttempts++;
        var checkRef = Guid.NewGuid();
        var idvResult = await idvProvider.VerifyIdentityAsync(new IdvVerificationRequest(
            ReferenceId: checkRef,
            DocumentType: idDoc.Type,
            DocumentFileName: idDoc.FileName,
            DocumentImageBase64: idDoc.ContentBase64,
            SelfieImageBase64: selfie.ContentBase64
        ), ct);

        db.VerificationChecks.Add(new VerificationCheck
        {
            CaseId = kycCase.Id,
            Type = CheckType.IDENTITY_DOC,
            Result = idvResult.DocumentResult,
            ExternalRef = idvResult.VerificationId,
            DetailsJson = JsonSerializer.Serialize(idvResult),
            CreatedAt = now
        });

        db.VerificationChecks.Add(new VerificationCheck
        {
            CaseId = kycCase.Id,
            Type = CheckType.LIVENESS,
            Result = idvResult.LivenessResult,
            ExternalRef = idvResult.VerificationId,
            DetailsJson = JsonSerializer.Serialize(idvResult),
            CreatedAt = now
        });

        if (idvResult.DocumentExpiresOn.HasValue)
            idDoc.ExpiresOn = idvResult.DocumentExpiresOn;

        // Alt 1B / K-BR-03: IDV failed
        if (idvResult.DocumentResult != CheckResult.PASS || idvResult.LivenessResult != CheckResult.PASS)
        {
            idDoc.Status = DocStatus.REJECTED;
            idDoc.RejectionReason = idvResult.DocumentResult != CheckResult.PASS ? "DOCUMENT_UNREADABLE" : "FACE_MISMATCH";

            if (kycCase.IdvAttempts >= 3)
            {
                kycCase.Status = CaseStatus.MANUAL_REVIEW;
                kycCase.UpdatedAt = now;
                AddAudit(kycCase.Id, "SYSTEM", KycActorType.SYSTEM, "IDV_MAX_ATTEMPTS_MANUAL_REVIEW",
                    CaseStatus.CHECKS_IN_PROGRESS.ToString(), CaseStatus.MANUAL_REVIEW.ToString(), now);
                await db.SaveChangesAsync(ct);
                return;
            }

            kycCase.Status = CaseStatus.PENDING_CUSTOMER;
            kycCase.UpdatedAt = now;
            var infoReq = new InformationRequest
            {
                CaseId = kycCase.Id,
                DocumentTypesCsv = $"{idDoc.Type},{DocType.SELFIE}",
                Message = $"Identity verification failed ({idDoc.RejectionReason}). Please upload clear documents.",
                DueAt = now.AddDays(30),
                Status = InfoRequestStatus.OPEN,
                CreatedAt = now
            };
            db.InformationRequests.Add(infoReq);
            AddAudit(kycCase.Id, "SYSTEM", KycActorType.SYSTEM, "IDV_FAILED",
                CaseStatus.CHECKS_IN_PROGRESS.ToString(), CaseStatus.PENDING_CUSTOMER.ToString(), now);
            await db.SaveChangesAsync(ct);

            await eventBus.PublishAsync("KYC", new KycInfoRequestedEvent(
                kycCase.Id, kycCase.CustomerId, kycCase.UserId, infoReq.Id,
                [idDoc.Type, DocType.SELFIE], infoReq.DueAt, Reminder: false), ct);
            return;
        }

        idDoc.Status = DocStatus.VERIFIED;
        selfie.Status = DocStatus.VERIFIED;

        // Step 5 / K-BR-04: Publish SCREENING_REQUESTED for subject
        var screeningId = Guid.NewGuid();
        db.VerificationChecks.Add(new VerificationCheck
        {
            CaseId = kycCase.Id,
            Type = CheckType.SANCTIONS,
            Result = CheckResult.PASS, // placeholder updated when SCREENING_COMPLETED arrives; ExternalRef links it
            ExternalRef = screeningId.ToString(),
            DetailsJson = "{\"status\":\"PENDING\"}",
            CreatedAt = now
        });
        await db.SaveChangesAsync(ct);

        await eventBus.PublishAsync("KYC", new ScreeningRequestedEvent(
            ScreeningId: screeningId,
            CaseId: kycCase.Id,
            CustomerId: kycCase.CustomerId,
            PartyRole: PartyRole.SUBJECT,
            SubjectType: SubjectType.INDIVIDUAL,
            Name: snapshot?.DisplayName ?? "Unknown",
            BirthDate: snapshot?.DateOfBirth,
            PersonalCodeOrRegistrationNumber: snapshot?.PersonalCode ?? string.Empty,
            CountryCode: snapshot?.Nationality ?? snapshot?.ResidenceCountry ?? "LT"
        ), ct);
    }

    private async Task RunLegalEntityChecksAsync(
        KycCase kycCase,
        SubjectSnapshot? snapshot,
        List<SnapshotParty> parties,
        CancellationToken ct)
    {
        var now = clock.UtcNow;
        var regNum = snapshot?.RegistrationNumber ?? string.Empty;
        var regCountry = snapshot?.RegistrationCountry ?? "LT";

        // Flow 2 step 3: Query company registry mock
        var registry = await registryProvider.LookupCompanyAsync(regNum, regCountry, ct);
        var registryPass = registry is not null
                           && registry.IsActive
                           && (string.IsNullOrWhiteSpace(snapshot?.DisplayName)
                               || string.Equals(registry.LegalName, snapshot.DisplayName, StringComparison.OrdinalIgnoreCase)
                               || registry.LegalName.Equals($"Company {regNum}", StringComparison.OrdinalIgnoreCase));

        db.VerificationChecks.Add(new VerificationCheck
        {
            CaseId = kycCase.Id,
            Type = CheckType.REGISTRY,
            Result = registryPass ? CheckResult.PASS : CheckResult.FAIL,
            ExternalRef = regNum,
            DetailsJson = JsonSerializer.Serialize(registry),
            CreatedAt = now
        });

        // UBO_MATCH check: every registry owner > 25% must be declared within 1 percentage point
        var declaredUbos = parties.Where(p => p.Role == PartyRole.UBO).ToList();
        var uboMatchPass = true;
        if (registry is not null)
        {
            foreach (var regOwner in registry.Shareholders.Where(s => s.SharePercent > 25.00m))
            {
                var matched = declaredUbos.FirstOrDefault(d =>
                    string.Equals(d.Name, regOwner.Name, StringComparison.OrdinalIgnoreCase) &&
                    d.SharePercent.HasValue &&
                    Math.Abs(d.SharePercent.Value - regOwner.SharePercent) <= 1.00m);
                if (matched is null)
                {
                    uboMatchPass = false;
                    break;
                }
            }
        }
        else
        {
            uboMatchPass = false;
        }

        db.VerificationChecks.Add(new VerificationCheck
        {
            CaseId = kycCase.Id,
            Type = CheckType.UBO_MATCH,
            Result = uboMatchPass ? CheckResult.PASS : CheckResult.FAIL,
            ExternalRef = regNum,
            DetailsJson = JsonSerializer.Serialize(new { uboMatchPass, declaredCount = declaredUbos.Count }),
            CreatedAt = now
        });

        // Flow 2 step 4 / K-BR-04: Publish SCREENING_REQUESTED for company, every active rep, and every UBO.
        var screeningEvents = new List<ScreeningRequestedEvent>();

        var companyScreeningId = Guid.NewGuid();
        db.VerificationChecks.Add(new VerificationCheck
        {
            CaseId = kycCase.Id,
            Type = CheckType.SANCTIONS,
            Result = CheckResult.PASS,
            ExternalRef = companyScreeningId.ToString(),
            DetailsJson = "{\"status\":\"PENDING\"}",
            CreatedAt = now
        });
        screeningEvents.Add(new ScreeningRequestedEvent(
            companyScreeningId, kycCase.Id, kycCase.CustomerId,
            PartyRole.SUBJECT, SubjectType.LEGAL_ENTITY,
            snapshot?.DisplayName ?? regNum, null, regNum, regCountry));

        foreach (var party in parties)
        {
            var partyScreeningId = Guid.NewGuid();
            db.VerificationChecks.Add(new VerificationCheck
            {
                CaseId = kycCase.Id,
                PartyId = party.Id,
                Type = CheckType.SANCTIONS,
                Result = CheckResult.PASS,
                ExternalRef = partyScreeningId.ToString(),
                DetailsJson = "{\"status\":\"PENDING\"}",
                CreatedAt = now
            });
            screeningEvents.Add(new ScreeningRequestedEvent(
                partyScreeningId, kycCase.Id, kycCase.CustomerId,
                party.Role, SubjectType.INDIVIDUAL,
                party.Name, null, party.PersonalCode ?? string.Empty,
                string.IsNullOrWhiteSpace(party.Country) ? regCountry : party.Country));
        }

        await db.SaveChangesAsync(ct);

        foreach (var ev in screeningEvents)
        {
            await eventBus.PublishAsync("KYC", ev, ct);
        }
    }

    public async Task EvaluateChecksAndDecideAsync(Guid caseId, CancellationToken ct = default)
    {
        var kycCase = await db.KycCases.FindAsync([caseId], ct);
        if (kycCase is null || kycCase.Status != CaseStatus.CHECKS_IN_PROGRESS) return;

        var checks = await db.VerificationChecks.Where(c => c.CaseId == caseId).ToListAsync(ct);
        // Wait until no pending screening placeholders remain
        if (checks.Any(c => c.DetailsJson == "{\"status\":\"PENDING\"}"))
            return;

        var snapshot = await db.SubjectSnapshots
            .Where(s => s.CustomerId == kycCase.CustomerId)
            .OrderByDescending(s => s.Version)
            .FirstOrDefaultAsync(ct);
        var parties = snapshot is null
            ? []
            : await db.SnapshotParties.Where(p => p.SnapshotId == snapshot.Id).ToListAsync(ct);

        var scoreResult = RiskScoringEngine.Calculate(kycCase, snapshot, parties, checks);
        var now = clock.UtcNow;

        kycCase.RiskScore = scoreResult.TotalScore;
        kycCase.RiskLevel = scoreResult.Level;
        kycCase.Version++;
        kycCase.UpdatedAt = now;

        var allPass = checks.All(c => c.Result == CheckResult.PASS);
        var anyUnclearedHit = checks.Any(c => c.IsUnclearedHit);

        // K-BR-06: Automatic approval only when LOW, every check is PASS, and no uncleared HIT.
        if (scoreResult.Level == RiskLevel.LOW && allPass && !anyUnclearedHit)
        {
            var approvalDate = DateOnly.FromDateTime(now.UtcDateTime);
            kycCase.Status = CaseStatus.APPROVED;
            kycCase.NextReviewDate = RiskScoringEngine.ComputeNextReviewDate(approvalDate, kycCase.RiskLevel);

            AddAudit(kycCase.Id, "SYSTEM", KycActorType.SYSTEM, "AUTO_APPROVED",
                CaseStatus.CHECKS_IN_PROGRESS.ToString(), CaseStatus.APPROVED.ToString(), now);
            await db.SaveChangesAsync(ct);

            await eventBus.PublishAsync("KYC", new KycApprovedEvent(
                kycCase.Id, kycCase.CustomerId, kycCase.UserId,
                kycCase.CaseType, kycCase.RiskLevel, kycCase.NextReviewDate.Value), ct);
        }
        else
        {
            kycCase.Status = CaseStatus.MANUAL_REVIEW;
            AddAudit(kycCase.Id, "SYSTEM", KycActorType.SYSTEM, "ESCALATED_MANUAL_REVIEW",
                CaseStatus.CHECKS_IN_PROGRESS.ToString(), CaseStatus.MANUAL_REVIEW.ToString(), now);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<KycCase> GetOpenCaseOrThrowAsync(Guid customerId, CancellationToken ct)
    {
        return await db.KycCases
            .Where(c => c.CustomerId == customerId &&
                        c.Status != CaseStatus.APPROVED &&
                        c.Status != CaseStatus.REJECTED &&
                        c.Status != CaseStatus.EXPIRED)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct)
            ?? throw new EBankException("CASE_NOT_FOUND", "No open KYC case found for this customer.", 404);
    }

    private static IReadOnlyList<DocType> GetRequiredDocuments(SubjectType subjectType) =>
        subjectType == SubjectType.INDIVIDUAL
            ? [DocType.PASSPORT, DocType.SELFIE, DocType.PROOF_OF_ADDRESS]
            : [DocType.REGISTRY_EXTRACT, DocType.UBO_DECLARATION];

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

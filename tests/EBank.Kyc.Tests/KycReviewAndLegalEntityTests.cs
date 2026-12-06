using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Errors;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Application;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using FluentAssertions;

namespace EBank.Kyc.Tests;

public sealed class KycReviewAndLegalEntityTests
{
    private static readonly byte[] DummyPdf = "%PDF-1.4 dummy"u8.ToArray();
    private static readonly byte[] DummyJpg = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02];

    [Fact]
    public async Task K_BR_07_And_K_BR_08_HighRiskPepCase_RequiresFourEyesAndAuditsDocumentViews()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var officer1 = Guid.NewGuid();
        var officer2 = Guid.NewGuid();

        await f.RegisteredHandler.HandleAsync(Guid.NewGuid(), new CustomerRegisteredEvent(
            customerId, userId, CustomerType.INDIVIDUAL, "Politikas", "pep@lt.lt", "+37060000050", Language.LT));

        var idDoc = await f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, "passport.jpg", "image/jpeg", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.SELFIE, "selfie.jpg", "image/jpeg", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.PROOF_OF_ADDRESS, "poa.pdf", "application/pdf", DummyPdf);
        await f.CaseService.SubmitCaseAsync(customerId);

        var screeningReq = f.Bus.OfType<ScreeningRequestedEvent>().Single();

        // AML returns PEP HIT -> RF-06 (+60) => HIGH risk => MANUAL_REVIEW
        await f.ScreeningCompletedHandler.HandleAsync(Guid.NewGuid(), new ScreeningCompletedEvent(
            screeningReq.ScreeningId,
            customerId,
            ScreeningResult.HIT,
            [new WatchlistMatchDetail(WatchlistType.PEP, "Politikas", WatchlistMatchType.NAME_AND_CODE)]));

        var kycCase = f.Db.KycCases.Single(c => c.CustomerId == customerId);
        kycCase.Status.Should().Be(CaseStatus.MANUAL_REVIEW);
        kycCase.RiskLevel.Should().Be(EBank.Kyc.Contracts.Enums.RiskLevel.HIGH);
        kycCase.RiskScore.Should().Be(60);

        // Queue returns the case
        var (queueItems, total) = await f.ReviewService.GetQueueAsync(status: CaseStatus.MANUAL_REVIEW);
        total.Should().Be(1);
        queueItems.Single().Id.Should().Be(kycCase.Id);

        // Officer 1 views document -> audited (KYC-09)
        var (bytes, _, _) = await f.ReviewService.GetDocumentContentAsync(kycCase.Id, idDoc.Id, officer1);
        bytes.Should().Equal(DummyJpg);

        // Officer 1 gives approval 1 -> AWAITING_SECOND_APPROVAL
        var app1 = await f.ReviewService.SubmitDecisionAsync(kycCase.Id, officer1,
            new SubmitDecisionRequest(Decision.APPROVE, "Verified source of wealth", null, null, null, kycCase.Version));
        app1.NewStatus.Should().Be(CaseStatus.AWAITING_SECOND_APPROVAL);

        // Same officer cannot give approval 2 -> 403 SAME_OFFICER_APPROVAL (K-BR-07)
        var sameOfficer = () => f.ReviewService.SubmitDecisionAsync(kycCase.Id, officer1,
            new SubmitDecisionRequest(Decision.APPROVE, "Second try", null, null, null, app1.Version));
        var sameEx = (await sameOfficer.Should().ThrowAsync<EBankException>()).Which;
        sameEx.Code.Should().Be("SAME_OFFICER_APPROVAL");
        sameEx.StatusCode.Should().Be(403);

        // Officer 2 gives approval 2 -> APPROVED + KYC_APPROVED published (1-year review for HIGH)
        var app2 = await f.ReviewService.SubmitDecisionAsync(kycCase.Id, officer2,
            new SubmitDecisionRequest(Decision.APPROVE, "Second approval OK", null, null, null, app1.Version));
        app2.NewStatus.Should().Be(CaseStatus.APPROVED);
        f.Bus.OfType<KycApprovedEvent>().Should().ContainSingle(e => e.CaseId == kycCase.Id);

        // KYC-09 Audit trail contains DOCUMENT_VIEWED, FIRST_APPROVAL, SECOND_APPROVAL
        var audit = await f.ReviewService.GetAuditTrailAsync(kycCase.Id);
        audit.Select(a => a.Action).Should().Contain(["DOCUMENT_VIEWED", "FIRST_APPROVAL", "SECOND_APPROVAL"]);
    }

    [Fact]
    public async Task K_BR_08_UnclearedSanctionsHit_BlocksApprovalUntilCleared()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var officer = Guid.NewGuid();

        await f.RegisteredHandler.HandleAsync(Guid.NewGuid(), new CustomerRegisteredEvent(
            customerId, userId, CustomerType.INDIVIDUAL, "Sanctioned", "s@lt.lt", "+37060000051", Language.LT));

        await f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, "passport.jpg", "image/jpeg", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.SELFIE, "selfie.jpg", "image/jpeg", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.PROOF_OF_ADDRESS, "poa.pdf", "application/pdf", DummyPdf);
        await f.CaseService.SubmitCaseAsync(customerId);

        var req = f.Bus.OfType<ScreeningRequestedEvent>().Single();
        await f.ScreeningCompletedHandler.HandleAsync(Guid.NewGuid(), new ScreeningCompletedEvent(
            req.ScreeningId, customerId, ScreeningResult.HIT,
            [new WatchlistMatchDetail(WatchlistType.SANCTIONS, "Sanctioned", WatchlistMatchType.NAME_ONLY)]));

        var kycCase = f.Db.KycCases.Single(c => c.CustomerId == customerId);
        var sanctionsCheck = f.Db.VerificationChecks.Single(c => c.CaseId == kycCase.Id && c.Type == CheckType.SANCTIONS);

        // Approving with uncleared sanctions HIT fails with 422 SANCTIONS_HIT_OPEN
        var blocked = () => f.ReviewService.SubmitDecisionAsync(kycCase.Id, officer,
            new SubmitDecisionRequest(Decision.APPROVE, null, null, null, null, kycCase.Version));
        (await blocked.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("SANCTIONS_HIT_OPEN");

        // Clear as false positive with comment -> then approve succeeds
        await f.ReviewService.ClearHitAsync(kycCase.Id, sanctionsCheck.Id, officer,
            new ClearHitRequest("Different DOB and nationality, false positive", kycCase.Version));

        var updatedCase = f.Db.KycCases.Single(c => c.Id == kycCase.Id);
        var approved = await f.ReviewService.SubmitDecisionAsync(kycCase.Id, officer,
            new SubmitDecisionRequest(Decision.APPROVE, "Approved after clearing false positive", null, null, null, updatedCase.Version));
        approved.NewStatus.Should().Be(CaseStatus.APPROVED);
    }

    [Fact]
    public async Task KYC_08_LegalEntityOnboarding_ChecksRepresentativesRegistryAndScreensAllParties()
    {
        using var f = new KycTestFixture();
        var repCustomerId = Guid.NewGuid();
        var repUserId = Guid.NewGuid();
        var companyCustomerId = Guid.NewGuid();

        // Register company
        await f.RegisteredHandler.HandleAsync(Guid.NewGuid(), new CustomerRegisteredEvent(
            companyCustomerId, repUserId, CustomerType.LEGAL_ENTITY, "Company 305123456",
            "ceo@baltic.lt", "+37060000099", Language.LT, "305123456", "LT", repCustomerId));

        // Update company structure with 1 rep and 1 UBO
        await f.ProfileUpdatedHandler.HandleAsync(Guid.NewGuid(), new CustomerProfileUpdatedEvent(
            companyCustomerId, repUserId, 2, CustomerType.LEGAL_ENTITY, "Company 305123456",
            "ceo@baltic.lt", "+37060000099", Language.LT,
            new AddressDto(AddressType.REGISTERED, "Gedimino 1", "Vilnius", "01103", "LT"),
            [new RepresentativeDto(repCustomerId, "Jonas CEO", "38801010001", RepRole.DIRECTOR, new DateOnly(2026, 1, 1), null)],
            [new BeneficialOwnerDto("Jonas CEO", "38801010001", "LT", 100.00m)]));

        await f.CaseService.UploadDocumentAsync(companyCustomerId, DocType.REGISTRY_EXTRACT, "reg.pdf", "application/pdf", DummyPdf);
        await f.CaseService.UploadDocumentAsync(companyCustomerId, DocType.UBO_DECLARATION, "ubo.pdf", "application/pdf", DummyPdf);

        // Representative does not have approved KYC yet -> 422 REPRESENTATIVE_NOT_VERIFIED
        var unverifiedRep = () => f.CaseService.SubmitCaseAsync(companyCustomerId);
        (await unverifiedRep.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("REPRESENTATIVE_NOT_VERIFIED");

        // Add approved KYC case for representative
        f.Db.KycCases.Add(new EBank.Kyc.Domain.KycCase
        {
            CustomerId = repCustomerId,
            UserId = repUserId,
            SubjectType = SubjectType.INDIVIDUAL,
            CaseType = CaseType.ONBOARDING,
            Status = CaseStatus.APPROVED,
            CreatedAt = f.Clock.UtcNow,
            UpdatedAt = f.Clock.UtcNow
        });
        await f.Db.SaveChangesAsync();

        // Now submit succeeds -> REGISTRY + UBO_MATCH checks created + 3 SCREENING_REQUESTED (company, rep, UBO)
        var submitted = await f.CaseService.SubmitCaseAsync(companyCustomerId);
        submitted.Status.Should().Be(CaseStatus.CHECKS_IN_PROGRESS);

        f.Db.VerificationChecks.Should().Contain(c => c.CaseId == submitted.Id && c.Type == CheckType.REGISTRY && c.Result == CheckResult.PASS);
        f.Db.VerificationChecks.Should().Contain(c => c.CaseId == submitted.Id && c.Type == CheckType.UBO_MATCH && c.Result == CheckResult.PASS);
        f.Bus.OfType<ScreeningRequestedEvent>().Where(e => e.CustomerId == companyCustomerId).Should().HaveCount(3);
    }
}

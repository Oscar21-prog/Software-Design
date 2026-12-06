using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;
using EBank.BuildingBlocks.Errors;
using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using FluentAssertions;

namespace EBank.Kyc.Tests;

public sealed class KycOnboardingAndIdvTests
{
    private static readonly byte[] DummyPdf = "%PDF-1.4 dummy"u8.ToArray();
    private static readonly byte[] DummyJpg = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02];

    [Fact]
    public async Task KYC_01_02_03_04_LowRiskIndividual_AutoApprovesAfterIdvAndClearScreening()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        // 1. CRM publishes CUSTOMER_REGISTERED -> KYC opens DRAFT case
        await f.RegisteredHandler.HandleAsync(Guid.NewGuid(), new CustomerRegisteredEvent(
            customerId, userId, CustomerType.INDIVIDUAL, "Jonas Jonaitis", "jonas@lt.lt", "+37060000001", Language.LT));

        f.Bus.OfType<KycCaseOpenedEvent>().Should().ContainSingle(e => e.CustomerId == customerId);

        // 2. Submitting without required documents fails with 422 DOCUMENTS_MISSING (K-BR-01)
        var missingAct = () => f.CaseService.SubmitCaseAsync(customerId);
        var missingEx = (await missingAct.Should().ThrowAsync<EBankException>()).Which;
        missingEx.Code.Should().Be("DOCUMENTS_MISSING");
        missingEx.StatusCode.Should().Be(422);

        // 3. Upload PASSPORT, SELFIE, PROOF_OF_ADDRESS (KYC-01 / K-BR-02)
        await f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, "passport.jpg", "image/jpeg", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.SELFIE, "selfie.png", "image/png", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.PROOF_OF_ADDRESS, "bill.pdf", "application/pdf", DummyPdf);

        // 4. Submit -> IDV passes (KYC-02), publishes SCREENING_REQUESTED (KYC-03)
        var submitted = await f.CaseService.SubmitCaseAsync(customerId);
        submitted.Status.Should().Be(CaseStatus.CHECKS_IN_PROGRESS);

        var screeningReq = f.Bus.OfType<ScreeningRequestedEvent>().Single();
        screeningReq.CustomerId.Should().Be(customerId);
        screeningReq.PartyRole.Should().Be(PartyRole.SUBJECT);

        // 5. AML answers SCREENING_COMPLETED (CLEAR) -> risk score LOW (0) -> auto-approved (K-BR-06)
        await f.ScreeningCompletedHandler.HandleAsync(Guid.NewGuid(), new ScreeningCompletedEvent(
            screeningReq.ScreeningId, customerId, ScreeningResult.CLEAR, []));

        var approvedCase = f.Db.KycCases.Single(c => c.CustomerId == customerId);
        approvedCase.Status.Should().Be(CaseStatus.APPROVED);
        approvedCase.RiskLevel.Should().Be(EBank.Kyc.Contracts.Enums.RiskLevel.LOW);
        approvedCase.NextReviewDate.Should().Be(DateOnly.FromDateTime(f.Clock.UtcNow.UtcDateTime).AddYears(5));

        f.Bus.OfType<KycApprovedEvent>().Should().ContainSingle(e => e.CustomerId == customerId);
    }

    [Fact]
    public async Task K_BR_02_ReplacingDocumentMarksPreviousReplaced_AndInvalidFormatRejected()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await f.RegisteredHandler.HandleAsync(Guid.NewGuid(), new CustomerRegisteredEvent(
            customerId, userId, CustomerType.INDIVIDUAL, "Ana", "ana@lt.lt", "+37060000009", Language.EN));

        var badFormat = () => f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, "virus.exe", "application/octet-stream", DummyJpg);
        (await badFormat.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");

        await f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, "old_pass.jpg", "image/jpeg", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, "new_pass.jpg", "image/jpeg", DummyJpg);

        var docs = await f.CaseService.GetCaseDocumentsAsync(customerId);
        docs.Should().HaveCount(2);
        docs.Single(d => d.FileName == "old_pass.jpg").Status.Should().Be(DocStatus.REJECTED);
        docs.Single(d => d.FileName == "old_pass.jpg").RejectionReason.Should().Be("REPLACED");
        docs.Single(d => d.FileName == "new_pass.jpg").Status.Should().Be(DocStatus.UPLOADED);
    }

    [Fact]
    public async Task K_BR_03_ThreeFailedIdvAttempts_EscalatesCaseToManualReview()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        await f.RegisteredHandler.HandleAsync(Guid.NewGuid(), new CustomerRegisteredEvent(
            customerId, userId, CustomerType.INDIVIDUAL, "Tomas", "tomas@lt.lt", "+37060000010", Language.LT));

        await f.CaseService.UploadDocumentAsync(customerId, DocType.SELFIE, "selfie.jpg", "image/jpeg", DummyJpg);
        await f.CaseService.UploadDocumentAsync(customerId, DocType.PROOF_OF_ADDRESS, "poa.pdf", "application/pdf", DummyPdf);

        // Attempts 1 and 2 fail -> PENDING_CUSTOMER + KYC_INFO_REQUESTED
        for (var i = 1; i <= 2; i++)
        {
            await f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, $"fail_attempt_{i}.jpg", "image/jpeg", DummyJpg);
            var res = await f.CaseService.SubmitCaseAsync(customerId);
            res.Status.Should().Be(CaseStatus.PENDING_CUSTOMER);
        }

        f.Bus.OfType<KycInfoRequestedEvent>().Should().HaveCount(2);

        // Attempt 3 fails -> MANUAL_REVIEW (K-BR-03)
        await f.CaseService.UploadDocumentAsync(customerId, DocType.PASSPORT, "fail_attempt_3.jpg", "image/jpeg", DummyJpg);
        var third = await f.CaseService.SubmitCaseAsync(customerId);
        third.Status.Should().Be(CaseStatus.MANUAL_REVIEW);
    }
}

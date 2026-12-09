using EBank.Crm.Contracts.Enums;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using EBank.Kyc.Domain;
using FluentAssertions;

namespace EBank.Kyc.Tests;

public sealed class KycLifecycleAndReviewJobsTests
{
    [Fact]
    public async Task K_BR_11_InfoRequest_SendsReminder7DaysBeforeDueAndExpiresAfterDueDate()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var now = f.Clock.UtcNow;

        var kycCase = new KycCase
        {
            CustomerId = customerId,
            UserId = userId,
            SubjectType = SubjectType.INDIVIDUAL,
            CaseType = CaseType.ONBOARDING,
            Status = CaseStatus.PENDING_CUSTOMER,
            CreatedAt = now,
            UpdatedAt = now
        };
        f.Db.KycCases.Add(kycCase);
        f.Db.InformationRequests.Add(new InformationRequest
        {
            CaseId = kycCase.Id,
            DocumentTypesCsv = "PROOF_OF_ADDRESS",
            Message = "Upload fresh utility bill",
            DueAt = now.AddDays(30),
            Status = InfoRequestStatus.OPEN,
            CreatedAt = now
        });
        await f.Db.SaveChangesAsync();

        // Day 10: neither reminder nor expiry
        f.Clock.Advance(TimeSpan.FromDays(10));
        var day10 = await f.LifecycleService.RunDailyReviewAndExpiryJobAsync();
        day10.RemindersSent.Should().Be(0);
        day10.CasesExpired.Should().Be(0);

        // Day 24 (6 days before due): sends 1 reminder (Reminder = true)
        f.Clock.Advance(TimeSpan.FromDays(14));
        var day24 = await f.LifecycleService.RunDailyReviewAndExpiryJobAsync();
        day24.RemindersSent.Should().Be(1);
        day24.CasesExpired.Should().Be(0);
        f.Bus.OfType<KycInfoRequestedEvent>().Should().ContainSingle(e => e.CaseId == kycCase.Id && e.Reminder);

        // Day 25: does not send a second reminder
        f.Clock.Advance(TimeSpan.FromDays(1));
        var day25 = await f.LifecycleService.RunDailyReviewAndExpiryJobAsync();
        day25.RemindersSent.Should().Be(0);

        // Day 31 (past due): expires case and publishes KYC_EXPIRED
        f.Clock.Advance(TimeSpan.FromDays(6));
        var day31 = await f.LifecycleService.RunDailyReviewAndExpiryJobAsync();
        day31.CasesExpired.Should().Be(1);

        f.Db.KycCases.Single(c => c.Id == kycCase.Id).Status.Should().Be(CaseStatus.EXPIRED);
        f.Bus.OfType<KycExpiredEvent>().Should().ContainSingle(e => e.CaseId == kycCase.Id);
    }

    [Fact]
    public async Task K_BR_10_DocumentExpiryEarlierThanNextReview_OpensPeriodicReview30DaysBefore()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var now = f.Clock.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        var approvedCase = new KycCase
        {
            CustomerId = customerId,
            UserId = userId,
            SubjectType = SubjectType.INDIVIDUAL,
            CaseType = CaseType.ONBOARDING,
            Status = CaseStatus.APPROVED,
            NextReviewDate = today.AddYears(5),
            CreatedAt = now.AddDays(-60),
            UpdatedAt = now.AddDays(-60)
        };
        f.Db.KycCases.Add(approvedCase);
        f.Db.Documents.Add(new Document
        {
            CaseId = approvedCase.Id,
            Type = DocType.PASSPORT,
            FileName = "passport.jpg",
            ContentType = "image/jpeg",
            Status = DocStatus.VERIFIED,
            ExpiresOn = today.AddDays(25), // within 30 days!
            UploadedAt = now.AddDays(-60)
        });
        await f.Db.SaveChangesAsync();

        var summary = await f.LifecycleService.RunDailyReviewAndExpiryJobAsync();
        summary.PeriodicCasesOpened.Should().Be(1);

        var periodic = f.Db.KycCases.Single(c => c.CaseType == CaseType.PERIODIC_REVIEW);
        periodic.CustomerId.Should().Be(customerId);
        periodic.DueDate.Should().Be(today.AddDays(25));
        periodic.Status.Should().Be(CaseStatus.PENDING_CUSTOMER);

        f.Bus.OfType<KycCaseOpenedEvent>().Should().ContainSingle(e => e.CaseId == periodic.Id && e.CaseType == CaseType.PERIODIC_REVIEW);
        f.Bus.OfType<KycInfoRequestedEvent>().Should().ContainSingle(e => e.CaseId == periodic.Id && e.DocumentTypes.Contains(DocType.PASSPORT));
    }

    [Fact]
    public async Task K_BR_12_SensitiveDataChanged_OpensChangeReviewAndAvoidsDuplicateOpenCase()
    {
        using var f = new KycTestFixture();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await f.SensitiveDataChangedHandler.HandleAsync(Guid.NewGuid(), new SensitiveDataChangedEvent(
            customerId,
            userId,
            Version: 3,
            FieldGroups: [SensitiveFieldGroup.NAME, SensitiveFieldGroup.ADDRESS],
            ChangedAt: f.Clock.UtcNow));

        var changeCase = f.Db.KycCases.Single(c => c.CustomerId == customerId);
        changeCase.CaseType.Should().Be(CaseType.CHANGE_REVIEW);
        changeCase.Status.Should().Be(CaseStatus.PENDING_CUSTOMER);

        var infoEv = f.Bus.OfType<KycInfoRequestedEvent>().Single();
        infoEv.DocumentTypes.Should().Contain(DocType.PASSPORT);
        infoEv.DocumentTypes.Should().Contain(DocType.PROOF_OF_ADDRESS);

        // Second SENSITIVE_DATA_CHANGED while a case is already open does NOT create a duplicate case
        await f.SensitiveDataChangedHandler.HandleAsync(Guid.NewGuid(), new SensitiveDataChangedEvent(
            customerId,
            userId,
            Version: 4,
            FieldGroups: [SensitiveFieldGroup.NATIONALITY],
            ChangedAt: f.Clock.UtcNow.AddMinutes(5)));

        f.Db.KycCases.Count(c => c.CustomerId == customerId).Should().Be(1);
        f.Db.AuditEvents.Should().Contain(a => a.CaseId == changeCase.Id && a.Action == "SENSITIVE_DATA_ATTACHED_TO_OPEN_CASE");
    }
}

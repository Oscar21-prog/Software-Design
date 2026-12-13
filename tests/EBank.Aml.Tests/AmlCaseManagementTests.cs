using EBank.Aml.Application;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Errors;
using FluentAssertions;

namespace EBank.Aml.Tests;

public sealed class AmlCaseManagementTests
{
    [Fact]
    public async Task AML06_GetAlertQueue_DefaultsToNewSortedByRiskScoreDescWithFormattedMoney()
    {
        using var fx = new AmlTestFixture();
        var c1 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Alice Low");
        var c2 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Bob High");

        // R1 only -> score 40, held = false
        var lowAlert = await fx.Screening.ScreenAsync(fx.BuildRequest(c1.CustomerId, amountEur: 16000.00m, country: "DE"));
        fx.Clock.Advance(TimeSpan.FromMinutes(1));
        // R3 -> score 70, held = true
        var highAlert = await fx.Screening.ScreenAsync(fx.BuildRequest(c2.CustomerId, amountEur: 500.00m, country: "KP"));

        var page = await fx.Cases.GetAlertQueueAsync();

        page.Page.Should().Be(0);
        page.Size.Should().Be(50);
        page.TotalItems.Should().Be(2);
        page.Items.Should().HaveCount(2);

        page.Items[0].Id.Should().Be(highAlert.AlertId!.Value);
        page.Items[0].RiskScore.Should().Be(70);
        page.Items[0].Status.Should().Be("NEW");
        page.Items[0].CustomerName.Should().Be("Bob High");
        page.Items[0].Amount.Should().Be("500.00");
        page.Items[0].Currency.Should().Be("EUR");
        page.Items[0].Held.Should().BeTrue();
        page.Items[0].RuleCodes.Should().Contain("R3");

        page.Items[1].Id.Should().Be(lowAlert.AlertId!.Value);
        page.Items[1].RiskScore.Should().Be(40);
        page.Items[1].Amount.Should().Be("16000.00");
        page.Items[1].Held.Should().BeFalse();
    }

    [Fact]
    public async Task AML06_GetAlertQueue_SupportsSortStatusAndValidation()
    {
        using var fx = new AmlTestFixture();
        var c = await fx.AddCustomerAsync(RiskLevel.LOW);
        var a1 = await fx.Screening.ScreenAsync(fx.BuildRequest(c.CustomerId, amountEur: 16000.00m, country: "DE"));
        fx.Clock.Advance(TimeSpan.FromMinutes(5));
        var a2 = await fx.Screening.ScreenAsync(fx.BuildRequest(c.CustomerId, amountEur: 17000.00m, country: "DE"));

        var ascCreated = await fx.Cases.GetAlertQueueAsync(status: "NEW", sort: "createdAt", page: 0, size: 1);
        ascCreated.TotalItems.Should().Be(2);
        ascCreated.Items.Should().ContainSingle().Which.Id.Should().Be(a1.AlertId!.Value);

        var secondPage = await fx.Cases.GetAlertQueueAsync(status: "NEW", sort: "createdAt", page: 1, size: 1);
        secondPage.Items.Should().ContainSingle().Which.Id.Should().Be(a2.AlertId!.Value);

        var actBadSort = () => fx.Cases.GetAlertQueueAsync(sort: "invalidField");
        (await actBadSort.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");

        var actBadStatus = () => fx.Cases.GetAlertQueueAsync(status: "UNKNOWN");
        (await actBadStatus.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");
    }

    [Fact]
    public async Task AML07_TakeAlert_CreatesInReviewCaseLinksAllCustomerNewAlertsAndWritesAudit()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Multi Alert Customer");
        var employeeId = Guid.NewGuid();

        var first = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 16000.00m, country: "DE"));
        var second = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 500.00m, country: "IR"));

        var taken = await fx.Cases.TakeAlertAsync(first.AlertId!.Value, employeeId);

        taken.CustomerId.Should().Be(customer.CustomerId);
        taken.AssignedEmployeeId.Should().Be(employeeId);
        taken.Status.Should().Be("IN_REVIEW");
        taken.ClosedAt.Should().BeNull();

        var dbAlerts = fx.Db.Alerts.Where(a => a.CustomerId == customer.CustomerId).ToList();
        dbAlerts.Should().HaveCount(2);
        dbAlerts.Should().OnlyContain(a => a.CaseId == taken.Id && a.Status == AlertStatus.IN_CASE);

        var audit = await fx.Audit.GetTrailAsync("AmlCase", taken.Id);
        audit.Should().ContainSingle();
        audit[0].Action.Should().Be("CASE_TAKEN");
        audit[0].EmployeeId.Should().Be(employeeId);
        audit[0].NewValue.Should().Contain(second.AlertId!.Value.ToString());
    }

    [Fact]
    public async Task AML07_TakeAlert_AlreadyTakenThrows409_AndMissingThrows404()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 20000.00m, country: "DE"));

        await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, Guid.NewGuid());

        var secondTake = () => fx.Cases.TakeAlertAsync(screened.AlertId!.Value, Guid.NewGuid());
        var ex409 = (await secondTake.Should().ThrowAsync<EBankException>()).Which;
        ex409.StatusCode.Should().Be(409);
        ex409.Code.Should().Be("ALERT_ALREADY_TAKEN");

        var missing = () => fx.Cases.TakeAlertAsync(Guid.NewGuid(), Guid.NewGuid());
        var ex404 = (await missing.Should().ThrowAsync<EBankException>()).Which;
        ex404.StatusCode.Should().Be(404);
        ex404.Code.Should().Be("NOT_FOUND");
    }

    [Fact]
    public async Task AML08_GetCaseDetails_ReturnsRulesWithWeightsTransactionCustomerEarlierCases90DayHistoryAndAudit()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.HIGH, name: "Detailed Customer");
        var employeeId = Guid.NewGuid();

        // Seed an earlier closed case for the same customer.
        var earlierCaseId = Guid.NewGuid();
        fx.Db.Cases.Add(new AmlCase
        {
            Id = earlierCaseId,
            CustomerId = customer.CustomerId,
            AssignedEmployeeId = employeeId,
            Status = CaseStatus.CLOSED_FALSE_POSITIVE,
            Comment = "Earlier verified",
            OpenedAt = fx.Clock.UtcNow.AddDays(-30),
            ClosedAt = fx.Clock.UtcNow.AddDays(-29),
            Version = 2
        });
        await fx.Db.SaveChangesAsync();

        // Seed completed outgoing transactions in the last 90 days (plus one outside 90 days).
        await fx.AddCompletedOutgoingAsync(customer.CustomerId, 250.00m, fx.Clock.UtcNow.AddDays(-2));
        await fx.AddCompletedOutgoingAsync(customer.CustomerId, 150.00m, fx.Clock.UtcNow.AddDays(-2));
        await fx.AddCompletedOutgoingAsync(customer.CustomerId, 999.00m, fx.Clock.UtcNow.AddDays(-100));

        var txId = Guid.NewGuid();
        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 16000.00m, country: "IR", referenceId: txId));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        var details = await fx.Cases.GetCaseDetailsAsync(createdCase.Id);

        details.Id.Should().Be(createdCase.Id);
        details.Status.Should().Be("IN_REVIEW");
        details.Alerts.Should().ContainSingle();
        details.Alerts[0].Rules.Should().Contain(r => r.Code == "R1" && r.Weight == 40);
        details.Alerts[0].Rules.Should().Contain(r => r.Code == "R3" && r.Weight == 70);

        details.Transaction.Should().NotBeNull();
        details.Transaction!.Id.Should().Be(txId);
        details.Transaction.Amount.Should().Be("16000.00");
        details.Transaction.CounterpartyCountry.Should().Be("IR");

        details.Customer.Id.Should().Be(customer.CustomerId);
        details.Customer.Name.Should().Be("Detailed Customer");
        details.Customer.KycRiskLevel.Should().Be("HIGH");

        details.EarlierCases.Should().ContainSingle().Which.Id.Should().Be(earlierCaseId);

        details.History.Should().HaveCount(90);
        var twoDaysAgo = DateOnly.FromDateTime(fx.Clock.UtcNow.AddDays(-2).UtcDateTime);
        details.History.Single(h => h.Date == twoDaysAgo).TotalOutgoingAmountEur.Should().Be("400.00");

        // Transactions within 90 days: the 2 completed ones + the 1 held screened tx (excludes -100d tx).
        details.Transactions.Should().HaveCount(3);
        details.Audit.Should().ContainSingle().Which.Action.Should().Be("CASE_TAKEN");
    }

    [Fact]
    public async Task AML09_ReleaseCase_ClosesCaseAndAlertsWritesAuditAndPublishesTransactionReleased()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var employeeId = Guid.NewGuid();
        var txId = Guid.NewGuid();

        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 500.00m, country: "KP", referenceId: txId));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        var closed = await fx.Cases.ReleaseOrCloseFalsePositiveAsync(
            createdCase.Id,
            new CloseCaseRequest("CLOSED_FALSE_POSITIVE", "Verified invoice with customer."),
            employeeId);

        closed.Status.Should().Be("CLOSED_FALSE_POSITIVE");
        closed.Comment.Should().Be("Verified invoice with customer.");
        closed.ClosedAt.Should().Be(fx.Clock.UtcNow);

        fx.Db.Alerts.Single(a => a.Id == screened.AlertId!.Value).Status.Should().Be(AlertStatus.CLOSED);
        fx.Db.Transactions.Single(t => t.Id == txId).Status.Should().Be(AmlTransactionStatus.PENDING);

        var released = fx.EventBus.OfType<TransactionReleasedEvent>().Should().ContainSingle().Subject;
        released.TransactionId.Should().Be(txId);
        released.CustomerId.Should().Be(customer.CustomerId);
        released.CaseId.Should().Be(createdCase.Id);

        var audit = await fx.Audit.GetTrailAsync("AmlCase", createdCase.Id);
        audit.Select(a => a.Action).Should().Equal("CASE_TAKEN", "CASE_RELEASED");
    }

    [Fact]
    public async Task AML09_CloseFalsePositive_WhenNoHeldAlerts_PublishesNoEvent_F2A4()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var employeeId = Guid.NewGuid();

        // R1 for LOW -> score 40 -> ALLOW, held = false
        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 16000.00m, country: "DE"));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        var closed = await fx.Cases.ReleaseOrCloseFalsePositiveAsync(
            createdCase.Id,
            new CloseCaseRequest("CLOSED_FALSE_POSITIVE", "Legitimate large purchase."),
            employeeId);

        closed.Status.Should().Be("CLOSED_FALSE_POSITIVE");
        fx.EventBus.OfType<TransactionReleasedEvent>().Should().BeEmpty();
        fx.EventBus.OfType<TransactionRejectedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task AML09_ReleaseCase_EnforcesCommentRequiredStatusValidationAndCaseClosed()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var employeeId = Guid.NewGuid();
        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 16000.00m, country: "DE"));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        var missingComment = () => fx.Cases.ReleaseOrCloseFalsePositiveAsync(
            createdCase.Id, new CloseCaseRequest("CLOSED_FALSE_POSITIVE", "   "), employeeId);
        var ex422 = (await missingComment.Should().ThrowAsync<EBankException>()).Which;
        ex422.StatusCode.Should().Be(422);
        ex422.Code.Should().Be("COMMENT_REQUIRED");

        var wrongStatus = () => fx.Cases.ReleaseOrCloseFalsePositiveAsync(
            createdCase.Id, new CloseCaseRequest("CLOSED_REPORTED", "Trying wrong endpoint"), employeeId);
        var ex400 = (await wrongStatus.Should().ThrowAsync<EBankException>()).Which;
        ex400.StatusCode.Should().Be(400);
        ex400.Code.Should().Be("VALIDATION_ERROR");

        // Close properly once, then verify second attempt returns 409 CASE_CLOSED.
        await fx.Cases.ReleaseOrCloseFalsePositiveAsync(
            createdCase.Id, new CloseCaseRequest("CLOSED_FALSE_POSITIVE", "OK"), employeeId);

        var again = () => fx.Cases.ReleaseOrCloseFalsePositiveAsync(
            createdCase.Id, new CloseCaseRequest("CLOSED_FALSE_POSITIVE", "Second try"), employeeId);
        var ex409 = (await again.Should().ThrowAsync<EBankException>()).Which;
        ex409.StatusCode.Should().Be(409);
        ex409.Code.Should().Be("CASE_CLOSED");
    }

    [Fact]
    public async Task AML10_AML11_ReportToFiu_SavesReportClosesCaseWritesAuditAndPublishesNeutralRejectedEvent()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.MEDIUM, name: "Suspicious Corp");
        var employeeId = Guid.NewGuid();
        var initiatorUserId = Guid.NewGuid();
        var txId = Guid.NewGuid();

        var screened = await fx.Screening.ScreenAsync(
            fx.BuildRequest(customer.CustomerId, amountEur: 5000.00m, country: "KP", referenceId: txId, initiatedByUserId: initiatorUserId));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        var result = await fx.Cases.ReportToFiuAsync(
            createdCase.Id,
            new ReportToFiuRequest("Confirmed sanctioned jurisdiction transfer.", "Transfer to KP", [txId]),
            employeeId);

        result.FiuReportRef.Should().Be("FNTT-2026-000123");
        result.ReportedAt.Should().Be(fx.Clock.UtcNow);

        fx.FiuClient.Submissions.Should().ContainSingle();
        fx.FiuClient.Submissions[0].CaseId.Should().Be(createdCase.Id);
        fx.FiuClient.Submissions[0].Customer.Name.Should().Be("Suspicious Corp");
        fx.FiuClient.Submissions[0].Transactions.Should().ContainSingle().Which.Id.Should().Be(txId);

        var persistedCase = await fx.Db.Cases.FindAsync(createdCase.Id);
        persistedCase!.Status.Should().Be(CaseStatus.CLOSED_REPORTED);
        persistedCase.Comment.Should().Be("Confirmed sanctioned jurisdiction transfer.");

        var persistedReport = fx.Db.FiuReports.Single(r => r.CaseId == createdCase.Id);
        persistedReport.FiuReference.Should().Be("FNTT-2026-000123");
        persistedReport.ReportedByEmployeeId.Should().Be(employeeId);

        fx.Db.Transactions.Single(t => t.Id == txId).Status.Should().Be(AmlTransactionStatus.REJECTED);
        fx.Db.Alerts.Single(a => a.Id == screened.AlertId!.Value).Status.Should().Be(AlertStatus.CLOSED);

        var rejected = fx.EventBus.OfType<TransactionRejectedEvent>().Should().ContainSingle().Subject;
        rejected.TransactionId.Should().Be(txId);
        rejected.CustomerId.Should().Be(customer.CustomerId);
        rejected.UserId.Should().Be(initiatorUserId);
        rejected.CaseId.Should().Be(createdCase.Id);

        // AML-11 tipping-off protection: TransactionRejectedEvent must expose NO reason or FNTT fields.
        var propertyNames = typeof(TransactionRejectedEvent).GetProperties().Select(p => p.Name).ToList();
        propertyNames.Should().NotContain(n => n.Contains("Reason", StringComparison.OrdinalIgnoreCase));
        propertyNames.Should().NotContain(n => n.Contains("Fiu", StringComparison.OrdinalIgnoreCase));
        propertyNames.Should().NotContain(n => n.Contains("Fntt", StringComparison.OrdinalIgnoreCase));

        var audit = await fx.Audit.GetTrailAsync("AmlCase", createdCase.Id);
        audit.Select(a => a.Action).Should().Equal("CASE_TAKEN", "CASE_REPORTED");
    }

    [Fact]
    public async Task AML10_ReportToFiu_WhenNoHeldAlerts_SavesReportAndPublishesNoRejectedEvent_F2A4()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var employeeId = Guid.NewGuid();

        // Card alert always has held = false (F1 A6).
        var screened = await fx.Screening.ScreenAsync(
            fx.BuildRequest(customer.CustomerId, amountEur: 500.00m, country: "KP", source: ScreeningSource.CARD));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        var result = await fx.Cases.ReportToFiuAsync(
            createdCase.Id,
            new ReportToFiuRequest("Suspicious card attempt.", "Merchant in KP", null),
            employeeId);

        result.FiuReportRef.Should().Be("FNTT-2026-000123");
        fx.Db.Cases.Single(c => c.Id == createdCase.Id).Status.Should().Be(CaseStatus.CLOSED_REPORTED);
        fx.EventBus.OfType<TransactionRejectedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task AML10_ReportToFiu_WhenFnttUnavailable_Throws502AndKeepsCaseOpenAndHoldsActive_F2A2()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var employeeId = Guid.NewGuid();
        var txId = Guid.NewGuid();

        var screened = await fx.Screening.ScreenAsync(
            fx.BuildRequest(customer.CustomerId, amountEur: 500.00m, country: "KP", referenceId: txId));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        fx.FiuClient.Handler = (_, _) => throw new HttpRequestException("FNTT connection refused");

        var act = () => fx.Cases.ReportToFiuAsync(
            createdCase.Id,
            new ReportToFiuRequest("Reporting attempt", "Suspicious", [txId]),
            employeeId);

        var ex502 = (await act.Should().ThrowAsync<EBankException>()).Which;
        ex502.StatusCode.Should().Be(502);
        ex502.Code.Should().Be("FIU_UNAVAILABLE");

        // F2 A2: case stays IN_REVIEW, alert stays IN_CASE with held = true, tx stays ON_HOLD, no event published.
        fx.Db.Cases.Single(c => c.Id == createdCase.Id).Status.Should().Be(CaseStatus.IN_REVIEW);
        fx.Db.Alerts.Single(a => a.Id == screened.AlertId!.Value).Status.Should().Be(AlertStatus.IN_CASE);
        fx.Db.Transactions.Single(t => t.Id == txId).Status.Should().Be(AmlTransactionStatus.ON_HOLD);
        fx.Db.FiuReports.Should().BeEmpty();
        fx.EventBus.OfType<TransactionRejectedEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task AML10_ReportToFiu_EnforcesCommentRequiredAndCaseClosed()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var employeeId = Guid.NewGuid();
        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 500.00m, country: "KP"));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, employeeId);

        var noComment = () => fx.Cases.ReportToFiuAsync(
            createdCase.Id, new ReportToFiuRequest("", "Reason", null), employeeId);
        (await noComment.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("COMMENT_REQUIRED");

        await fx.Cases.ReportToFiuAsync(
            createdCase.Id, new ReportToFiuRequest("Confirmed", "Reason", null), employeeId);

        var alreadyClosed = () => fx.Cases.ReportToFiuAsync(
            createdCase.Id, new ReportToFiuRequest("Duplicate", "Reason", null), employeeId);
        var ex409 = (await alreadyClosed.Should().ThrowAsync<EBankException>()).Which;
        ex409.StatusCode.Should().Be(409);
        ex409.Code.Should().Be("CASE_CLOSED");
    }

    [Fact]
    public async Task D021_DefaultEmployees_AreSeededWithCbsMatchingIdsAndShownInAudit()
    {
        using var fx = new AmlTestFixture();

        var employees = fx.Db.Employees.OrderBy(e => e.UserId).ToList();
        employees.Should().HaveCount(5);
        employees.Should().Contain(e => e.UserId == DefaultAmlEmployees.SupportUserId && e.Role == EmployeeRole.SUPPORT);
        employees.Should().Contain(e => e.UserId == DefaultAmlEmployees.ComplianceUserId && e.Role == EmployeeRole.COMPLIANCE);
        employees.Should().Contain(e => e.UserId == DefaultAmlEmployees.LoanOfficerUserId && e.Role == EmployeeRole.LOAN_OFFICER);
        employees.Should().Contain(e => e.UserId == DefaultAmlEmployees.AccountantUserId && e.Role == EmployeeRole.ACCOUNTANT);
        employees.Should().Contain(e => e.UserId == DefaultAmlEmployees.AdminUserId && e.Role == EmployeeRole.ADMIN);

        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(customer.CustomerId, amountEur: 500.00m, country: "KP"));
        var createdCase = await fx.Cases.TakeAlertAsync(screened.AlertId!.Value, DefaultAmlEmployees.ComplianceUserId);

        var details = await fx.Cases.GetCaseDetailsAsync(createdCase.Id);
        details.Audit.Should().ContainSingle();
        details.Audit[0].EmployeeId.Should().Be(DefaultAmlEmployees.ComplianceUserId);
        details.Audit[0].EmployeeName.Should().Be("Compliance Officer");
    }
}

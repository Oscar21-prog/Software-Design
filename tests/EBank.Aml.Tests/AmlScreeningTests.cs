using EBank.Aml.Contracts.Enums;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Errors;
using FluentAssertions;

namespace EBank.Aml.Tests;

public sealed class AmlScreeningTests
{
    [Fact]
    public void SeedData_LoadsDefaultRulesCountriesConfigAndWatchlist()
    {
        using var f = new AmlTestFixture();

        f.Db.Rules.Select(r => r.Code).Should().BeEquivalentTo(["R1", "R2", "R3"]);
        f.Db.HighRiskCountries.Select(c => c.CountryCode).Should().BeEquivalentTo(["KP", "IR"]);
        f.Db.Configs.Should().HaveCount(8);
        f.Db.WatchlistEntries.Should().HaveCount(3);
    }

    [Fact]
    public async Task AML01_CleanTransaction_ReturnsAllowWithoutAlert()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW);
        var req = f.BuildRequest(customer.CustomerId, amountEur: 250.00m, country: "DE");

        var res = await f.Screening.ScreenAsync(req);

        res.Decision.Should().Be(ScreeningDecision.ALLOW);
        res.AlertId.Should().BeNull();
        res.RiskScore.Should().Be(0);
        f.Db.Transactions.Should().ContainSingle(t => t.Id == req.ReferenceId && t.Status == AmlTransactionStatus.PENDING);
        f.Db.Alerts.Should().BeEmpty();
    }

    [Fact]
    public async Task AML01_MissingCustomerReplica_FallsBackToLowRiskAndAllowsCleanTransfer()
    {
        using var f = new AmlTestFixture();
        var req = f.BuildRequest(Guid.NewGuid(), amountEur: 500.00m, country: "LT");

        var res = await f.Screening.ScreenAsync(req);

        res.Decision.Should().Be(ScreeningDecision.ALLOW);
        res.AlertId.Should().BeNull();
        res.RiskScore.Should().Be(0);
    }

    [Fact]
    public async Task AML01_InvalidRequest_ThrowsValidationError()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync();
        var badDirection = f.BuildRequest(customer.CustomerId) with { Direction = "INCOMING" };
        var badAmount = f.BuildRequest(customer.CustomerId) with { AmountEur = "-10.00" };
        var badCountry = f.BuildRequest(customer.CustomerId) with { CounterpartyCountry = "LTU" };

        await f.Screening.Invoking(s => s.ScreenAsync(badDirection))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR" && e.StatusCode == 400);
        await f.Screening.Invoking(s => s.ScreenAsync(badAmount))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR" && e.StatusCode == 400);
        await f.Screening.Invoking(s => s.ScreenAsync(badCountry))
            .Should().ThrowAsync<EBankException>().Where(e => e.Code == "VALIDATION_ERROR" && e.StatusCode == 400);
    }

    [Fact]
    public async Task AML02_AML05_R1_LargeAmount_LowRisk_ReturnsAllowWithUnheldAlert()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW);
        var req = f.BuildRequest(customer.CustomerId, amountEur: 16_000.00m, country: "DE");

        var res = await f.Screening.ScreenAsync(req);

        // R1 weight 40 * LOW 1.0 = 40 (< 70, action ALERT) -> ALLOW + unheld alert (F1 A1).
        res.Decision.Should().Be(ScreeningDecision.ALLOW);
        res.RiskScore.Should().Be(40);
        res.AlertId.Should().NotBeNull();

        var alert = f.Db.Alerts.Single();
        alert.Id.Should().Be(res.AlertId!.Value);
        alert.Held.Should().BeFalse();
        alert.Status.Should().Be(AlertStatus.NEW);
        alert.RuleCodes.Should().BeEquivalentTo(["R1"]);
    }

    [Fact]
    public async Task AML02_AML05_R1_LargeAmount_HighRisk_ReturnsHoldWithHeldAlert()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.HIGH);
        var req = f.BuildRequest(customer.CustomerId, amountEur: 16_000.00m, country: "DE");

        var res = await f.Screening.ScreenAsync(req);

        // R1 weight 40 * HIGH 2.0 = 80 (>= 70) -> HOLD + held alert (F1 A2).
        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.RiskScore.Should().Be(80);
        res.AlertId.Should().NotBeNull();

        var alert = f.Db.Alerts.Single();
        alert.Held.Should().BeTrue();
        alert.RuleCodes.Should().BeEquivalentTo(["R1"]);
        f.Db.Transactions.Single(t => t.Id == req.ReferenceId).Status.Should().Be(AmlTransactionStatus.ON_HOLD);
    }

    [Fact]
    public async Task AML02_R2_Structuring_FiveTransfersIn24h_MediumRisk_ReturnsHold()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.MEDIUM);

        // 4 completed outgoing transfers in the last 24h, each < 15,000 EUR (total 12,000 EUR).
        for (var i = 1; i <= 4; i++)
            await f.AddCompletedOutgoingAsync(customer.CustomerId, 3_000.00m, f.Clock.UtcNow.AddHours(-i));

        // 5th transfer of 4,000 EUR brings rolling 24h total to 16,000 EUR (> 15,000 EUR).
        var req = f.BuildRequest(customer.CustomerId, amountEur: 4_000.00m, country: "LT");
        var res = await f.Screening.ScreenAsync(req);

        // R2 weight 50 * MEDIUM 1.5 = 75 (>= 70) -> HOLD.
        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.RiskScore.Should().Be(75);
        res.AlertId.Should().NotBeNull();
        f.Db.Alerts.Single().RuleCodes.Should().BeEquivalentTo(["R2"]);
        f.Db.Alerts.Single().Held.Should().BeTrue();
    }

    [Fact]
    public async Task AML02_R2_Structuring_TransfersOlderThan24h_DoNotTrigger()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.MEDIUM);

        for (var i = 1; i <= 4; i++)
            await f.AddCompletedOutgoingAsync(customer.CustomerId, 4_000.00m, f.Clock.UtcNow.AddHours(-25 - i));

        var req = f.BuildRequest(customer.CustomerId, amountEur: 4_000.00m, country: "LT");
        var res = await f.Screening.ScreenAsync(req);

        res.Decision.Should().Be(ScreeningDecision.ALLOW);
        res.RiskScore.Should().Be(0);
        res.AlertId.Should().BeNull();
    }

    [Fact]
    public async Task AML02_R3_HighRiskCountry_ReturnsHoldAndCapsScoreAt100()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.MEDIUM);
        var req = f.BuildRequest(customer.CustomerId, amountEur: 100.00m, country: "IR");

        var res = await f.Screening.ScreenAsync(req);

        // Spec §11.3.1 example: R3 (70) * MEDIUM (1.5) = 105 -> capped at 100, action HOLD.
        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.RiskScore.Should().Be(100);
        res.AlertId.Should().NotBeNull();
        f.Db.Alerts.Single().RuleCodes.Should().BeEquivalentTo(["R3"]);
        f.Db.Alerts.Single().Held.Should().BeTrue();
    }

    [Fact]
    public async Task AML02_F1_A6_CardTransactionHold_SetsAlertHeldFalseAndTransactionDeclined()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW);
        var req = f.BuildRequest(customer.CustomerId, amountEur: 50.00m, country: "KP", source: ScreeningSource.CARD);

        var res = await f.Screening.ScreenAsync(req);

        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.RiskScore.Should().Be(70);
        f.Db.Alerts.Single().Held.Should().BeFalse();
        f.Db.Transactions.Single(t => t.Id == req.ReferenceId).Status.Should().Be(AmlTransactionStatus.DECLINED);
    }

    [Fact]
    public async Task AML03_CustomerWithNewHeldAlert_HoldsSubsequentCleanTransaction()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW);

        // First transaction triggers R3 -> creates NEW alert with held = true.
        await f.Screening.ScreenAsync(f.BuildRequest(customer.CustomerId, amountEur: 100.00m, country: "KP"));

        // Second clean transaction must still be held by AML-03 (F1 A3).
        var secondReq = f.BuildRequest(customer.CustomerId, amountEur: 20.00m, country: "LT");
        var res = await f.Screening.ScreenAsync(secondReq);

        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.AlertId.Should().NotBeNull();
        var secondAlert = f.Db.Alerts.Single(a => a.ReferenceId == secondReq.ReferenceId);
        secondAlert.Held.Should().BeTrue();
        secondAlert.Status.Should().Be(AlertStatus.NEW);
        secondAlert.CaseId.Should().BeNull();
    }

    [Fact]
    public async Task AML03_CustomerWithUnheldAlert_DoesNotHoldSubsequentCleanTransaction()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW);

        // First transaction matches R1 for LOW risk -> ALLOW, alert has held = false (F1 A1).
        await f.Screening.ScreenAsync(f.BuildRequest(customer.CustomerId, amountEur: 16_000.00m, country: "DE"));

        // F1 A1: alerts with held = false do not stop new transactions.
        var res = await f.Screening.ScreenAsync(f.BuildRequest(customer.CustomerId, amountEur: 20.00m, country: "LT"));

        res.Decision.Should().Be(ScreeningDecision.ALLOW);
        res.AlertId.Should().BeNull();
    }

    [Fact]
    public async Task AML03_CustomerWithOpenCase_HoldsCleanTransactionAndLinksAlertToCase()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW);
        var openCase = new AmlCase
        {
            Id = Guid.NewGuid(),
            CustomerId = customer.CustomerId,
            AssignedEmployeeId = Guid.NewGuid(),
            Status = CaseStatus.IN_REVIEW,
            OpenedAt = f.Clock.UtcNow.AddMinutes(-10)
        };
        f.Db.Cases.Add(openCase);
        await f.Db.SaveChangesAsync();

        var req = f.BuildRequest(customer.CustomerId, amountEur: 50.00m, country: "LT");
        var res = await f.Screening.ScreenAsync(req);

        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.AlertId.Should().NotBeNull();
        var alert = f.Db.Alerts.Single(a => a.ReferenceId == req.ReferenceId);
        alert.Held.Should().BeTrue();
        alert.CaseId.Should().Be(openCase.Id);
        alert.Status.Should().Be(AlertStatus.IN_CASE);
    }

    [Fact]
    public async Task AML03_F1_A7_KycRejectedCustomer_ReturnsHold()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW, AmlKycStatus.REJECTED);

        var res = await f.Screening.ScreenAsync(f.BuildRequest(customer.CustomerId, amountEur: 10.00m, country: "LT"));

        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.AlertId.Should().NotBeNull();
        f.Db.Alerts.Single().Held.Should().BeTrue();
    }

    [Fact]
    public async Task AMLNFR06_RepeatedReferenceId_ReturnsOriginalDecisionWithoutSecondAlert()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.HIGH);
        var refId = Guid.NewGuid();
        var req = f.BuildRequest(customer.CustomerId, amountEur: 16_000.00m, country: "DE", referenceId: refId);

        var first = await f.Screening.ScreenAsync(req);
        var second = await f.Screening.ScreenAsync(req);

        second.Should().Be(first);
        f.Db.Transactions.Count(t => t.Id == refId).Should().Be(1);
        f.Db.Alerts.Count(a => a.ReferenceId == refId).Should().Be(1);
    }

    [Fact]
    public async Task AMLNFR06_RepeatedReferenceId_ForAllow_ReturnsAllowWithoutDuplicateTransaction()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.LOW);
        var refId = Guid.NewGuid();
        var req = f.BuildRequest(customer.CustomerId, amountEur: 50.00m, country: "LT", referenceId: refId);

        var first = await f.Screening.ScreenAsync(req);
        var second = await f.Screening.ScreenAsync(req);

        first.Decision.Should().Be(ScreeningDecision.ALLOW);
        second.Should().Be(first);
        f.Db.Transactions.Count(t => t.Id == refId).Should().Be(1);
        f.Db.Alerts.Should().BeEmpty();
    }
}

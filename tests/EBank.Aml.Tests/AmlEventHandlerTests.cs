using EBank.Aml.Contracts.Enums;
using EBank.Aml.Domain;
using EBank.Cbs.Contracts.Enums;
using EBank.Cbs.Contracts.Events;
using EBank.Crm.Contracts.Events;
using EBank.Kyc.Contracts.Events;
using FluentAssertions;
using CbsDirection = EBank.Cbs.Contracts.Enums.TransactionDirection;
using CrmCustomerType = EBank.Crm.Contracts.Enums.CustomerType;
using CrmKycStatus = EBank.Crm.Contracts.Enums.KycStatus;
using CrmRiskLevel = EBank.Crm.Contracts.Enums.RiskLevel;
using KycCaseType = EBank.Kyc.Contracts.Enums.CaseType;
using KycRejectReason = EBank.Kyc.Contracts.Enums.RejectReason;
using KycRiskLevel = EBank.Kyc.Contracts.Enums.RiskLevel;

namespace EBank.Aml.Tests;

public sealed class AmlEventHandlerTests
{
    [Fact]
    public async Task TransactionCompleted_UpdatesPrescreenedTransactionAndIgnoresInternalIncomingCopy()
    {
        using var f = new AmlTestFixture();
        var payer = await f.AddCustomerAsync(RiskLevel.LOW);
        var payeeId = Guid.NewGuid();
        var txId = Guid.NewGuid();

        var req = f.BuildRequest(payer.CustomerId, amountEur: 250.00m, country: "LT", referenceId: txId);
        await f.Screening.ScreenAsync(req);

        // CBS publishes both OUTGOING (sender) and INCOMING (recipient) with the same TransactionId.
        var outgoingEvent = new TransactionCompletedEvent(
            req.InitiatedByUserId, payer.CustomerId, txId, req.AccountId!.Value, TransactionType.INTERNAL,
            250.00m, "EUR", 250.00m, CbsDirection.OUTGOING, "Ona Onaitė", "LT");
        var incomingEvent = new TransactionCompletedEvent(
            Guid.NewGuid(), payeeId, txId, Guid.NewGuid(), TransactionType.INTERNAL,
            250.00m, "EUR", 250.00m, CbsDirection.INCOMING, payer.Name, "LT");

        await f.OnTransactionCompleted.HandleAsync(Guid.NewGuid(), outgoingEvent);
        await f.OnTransactionCompleted.HandleAsync(Guid.NewGuid(), incomingEvent);

        var tx = f.Db.Transactions.Single(t => t.Id == txId);
        tx.Status.Should().Be(AmlTransactionStatus.COMPLETED);
        tx.Direction.Should().Be(Domain.TransactionDirection.OUTGOING);
        tx.CustomerId.Should().Be(payer.CustomerId);
        f.Db.Alerts.Should().BeEmpty();
    }

    [Fact]
    public async Task TransactionCompleted_UnscreenedFallbackMatchingR3_CreatesUnheldAlert()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync(RiskLevel.MEDIUM);
        var txId = Guid.NewGuid();

        // F1 A4 -> A5: transaction <= 1,000 EUR executed without pre-screening during AML outage, to high-risk country IR.
        var ev = new TransactionCompletedEvent(
            Guid.NewGuid(), customer.CustomerId, txId, Guid.NewGuid(), TransactionType.SWIFT,
            800.00m, "EUR", 800.00m, CbsDirection.OUTGOING, "Tehran Trading", "IR");

        await f.OnTransactionCompleted.HandleAsync(Guid.NewGuid(), ev);

        f.Db.Transactions.Should().ContainSingle(t => t.Id == txId && t.Status == AmlTransactionStatus.COMPLETED);
        var alert = f.Db.Alerts.Single(a => a.ReferenceId == txId);
        alert.Held.Should().BeFalse(); // F1 A5: nothing is held post-execution
        alert.RiskScore.Should().Be(100); // R3 (70) * MEDIUM (1.5) = 105 -> 100
        alert.RuleCodes.Should().BeEquivalentTo(["R3"]);
        alert.Status.Should().Be(AlertStatus.NEW);
    }

    [Fact]
    public async Task AmlScreeningFailed_CreatesManualReviewAlertScore100HeldTrue()
    {
        using var f = new AmlTestFixture();
        var customer = await f.AddCustomerAsync();
        var txId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var ev = new AmlScreeningFailedEvent(txId, customer.CustomerId);

        await f.OnAmlScreeningFailed.HandleAsync(eventId, ev);
        await f.OnAmlScreeningFailed.HandleAsync(eventId, ev); // duplicate ignored

        var alert = f.Db.Alerts.Single(a => a.ReferenceId == txId);
        alert.Reason.Should().Be(AlertReason.SCREENING_FAILED);
        alert.RuleCodes.Should().BeEmpty();
        alert.RiskScore.Should().Be(100);
        alert.Held.Should().BeTrue();
        alert.Status.Should().Be(AlertStatus.NEW);
        f.Db.Transactions.Should().ContainSingle(t => t.Id == txId && t.Status == AmlTransactionStatus.ON_HOLD);
    }

    [Fact]
    public async Task KycApproved_UpdatesCustomerRiskLevelUsedByScreening()
    {
        using var f = new AmlTestFixture();
        var customerId = Guid.NewGuid();
        var ev = new KycApprovedEvent(Guid.NewGuid(), customerId, Guid.NewGuid(), KycCaseType.ONBOARDING, KycRiskLevel.HIGH, new DateOnly(2027, 12, 2));

        await f.OnKycApproved.HandleAsync(Guid.NewGuid(), ev);

        var customer = f.Db.Customers.Single(c => c.CustomerId == customerId);
        customer.KycRiskLevel.Should().Be(RiskLevel.HIGH);
        customer.KycStatus.Should().Be(AmlKycStatus.APPROVED);

        // Verify screening uses the updated HIGH risk level (R1: 40 * 2.0 = 80 -> HOLD).
        var res = await f.Screening.ScreenAsync(f.BuildRequest(customerId, amountEur: 16_000.00m, country: "DE"));
        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.RiskScore.Should().Be(80);
    }

    [Fact]
    public async Task KycRejected_SetsRejectedStatusAndTriggersF1A7Hold()
    {
        using var f = new AmlTestFixture();
        var customerId = Guid.NewGuid();
        var ev = new KycRejectedEvent(Guid.NewGuid(), customerId, Guid.NewGuid(), KycCaseType.ONBOARDING, KycRejectReason.SANCTIONS_MATCH);

        await f.OnKycRejected.HandleAsync(Guid.NewGuid(), ev);

        var res = await f.Screening.ScreenAsync(f.BuildRequest(customerId, amountEur: 50.00m, country: "LT"));
        res.Decision.Should().Be(ScreeningDecision.HOLD);
        res.AlertId.Should().NotBeNull();
    }

    [Fact]
    public async Task CustomerActivated_StoresCustomerSinceAndTypeIdempotently()
    {
        using var f = new AmlTestFixture();
        var customerId = Guid.NewGuid();
        var activatedAt = new DateTimeOffset(2026, 11, 20, 9, 30, 0, TimeSpan.Zero);
        var eventId = Guid.NewGuid();
        var ev = new CustomerActivatedEvent(customerId, Guid.NewGuid(), CrmCustomerType.LEGAL_ENTITY, CrmKycStatus.APPROVED, CrmRiskLevel.MEDIUM, activatedAt);

        await f.OnCustomerActivated.HandleAsync(eventId, ev);
        await f.OnCustomerActivated.HandleAsync(eventId, ev); // duplicate ignored

        var customer = f.Db.Customers.Single(c => c.CustomerId == customerId);
        customer.Type.Should().Be(AmlCustomerType.LEGAL_ENTITY);
        customer.CustomerSince.Should().Be(new DateOnly(2026, 11, 20));
        customer.KycRiskLevel.Should().Be(RiskLevel.MEDIUM);
        customer.KycStatus.Should().Be(AmlKycStatus.APPROVED);
    }
}

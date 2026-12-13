using System.Security.Claims;
using EBank.Aml.Api;
using EBank.Aml.Application;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Domain;
using EBank.BuildingBlocks.Errors;
using EBank.Cards.Contracts.Events;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace EBank.Aml.Tests;

public sealed class AmlPostScreeningAndFilterTests
{
    [Fact]
    public async Task AML04_CardTransactionAuthorized_UnscreenedHighRiskMerchant_CreatesCardAlertWithHeldFalse()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.MEDIUM);
        var authId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await fx.OnCardTransactionAuthorized.HandleAsync(Guid.NewGuid(), new CardTransactionAuthorizedEvent(
            UserId: userId,
            CustomerId: customer.CustomerId,
            CardAuthorizationId: authId,
            CardId: Guid.NewGuid(),
            TransactionId: null,
            Amount: "450.00",
            Currency: "EUR",
            AmountEur: "450.00",
            MerchantName: "Pyongyang Shop",
            MerchantCountry: "KP",
            CardLast4: "4242"));

        var tx = await fx.Db.Transactions.FindAsync(authId);
        tx.Should().NotBeNull();
        tx!.Source.Should().Be(ScreeningSource.CARD);
        tx.Status.Should().Be(AmlTransactionStatus.COMPLETED);
        tx.AmountEur.Should().Be(450.00m);
        tx.CounterpartyName.Should().Be("Pyongyang Shop");
        tx.CounterpartyCountry.Should().Be("KP");

        var alert = fx.Db.Alerts.Single(a => a.ReferenceId == authId);
        alert.Source.Should().Be(ScreeningSource.CARD);
        alert.Held.Should().BeFalse(); // F1 A5/A6: already authorized, nothing is held
        alert.Status.Should().Be(AlertStatus.NEW);
        alert.RuleCodes.Should().Contain("R3");
        alert.RiskScore.Should().Be(100); // 70 * 1.5 capped at 100
    }

    [Fact]
    public async Task AML04_CardTransactionAuthorized_UnscreenedTriggersR2Structuring_CreatesAlertWithHeldFalse()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);

        // 4 completed outgoing transfers of 4,000 EUR in the last 24h (total 16,000 EUR)
        for (var i = 1; i <= 4; i++)
        {
            await fx.AddCompletedOutgoingAsync(customer.CustomerId, 4000.00m, fx.Clock.UtcNow.AddHours(-i));
        }

        // 5th transaction (<= 1,000 EUR unscreened card fallback) brings count to 5 and total > 15,000 EUR -> R2!
        var authId = Guid.NewGuid();
        await fx.OnCardTransactionAuthorized.HandleAsync(Guid.NewGuid(), new CardTransactionAuthorizedEvent(
            UserId: Guid.NewGuid(),
            CustomerId: customer.CustomerId,
            CardAuthorizationId: authId,
            CardId: Guid.NewGuid(),
            TransactionId: null,
            Amount: "800.00",
            Currency: "EUR",
            AmountEur: "800.00",
            MerchantName: "Local Store",
            MerchantCountry: "LT",
            CardLast4: "1234"));

        var alert = fx.Db.Alerts.Single(a => a.ReferenceId == authId);
        alert.RuleCodes.Should().Contain("R2");
        alert.RiskScore.Should().Be(50);
        alert.Held.Should().BeFalse();
    }

    [Fact]
    public async Task AML04_CardTransactionAuthorized_AlreadyScreened_UpdatesStatusWithoutDuplicateAlert()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var authId = Guid.NewGuid();

        // Pre-screened card purchase (R1 -> ALLOW with alert, held = false)
        await fx.Screening.ScreenAsync(fx.BuildRequest(
            customer.CustomerId, amountEur: 16000.00m, country: "LT", source: ScreeningSource.CARD, referenceId: authId));

        await fx.OnCardTransactionAuthorized.HandleAsync(Guid.NewGuid(), new CardTransactionAuthorizedEvent(
            UserId: Guid.NewGuid(),
            CustomerId: customer.CustomerId,
            CardAuthorizationId: authId,
            CardId: Guid.NewGuid(),
            TransactionId: null,
            Amount: "16000.00",
            Currency: "EUR",
            AmountEur: "16000.00",
            MerchantName: "Luxury Store",
            MerchantCountry: "LT",
            CardLast4: "9999"));

        fx.Db.Alerts.Count(a => a.ReferenceId == authId).Should().Be(1);
        fx.Db.Transactions.Single(t => t.Id == authId).Status.Should().Be(AmlTransactionStatus.COMPLETED);
    }

    [Fact]
    public async Task AML04_CardTransactionAuthorized_DuplicateEventId_IsIdempotent()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW);
        var eventId = Guid.NewGuid();
        var evt = new CardTransactionAuthorizedEvent(
            UserId: Guid.NewGuid(),
            CustomerId: customer.CustomerId,
            CardAuthorizationId: Guid.NewGuid(),
            CardId: Guid.NewGuid(),
            TransactionId: null,
            Amount: "300.00",
            Currency: "EUR",
            AmountEur: "300.00",
            MerchantName: "Tehran Shop",
            MerchantCountry: "IR",
            CardLast4: "0001");

        await fx.OnCardTransactionAuthorized.HandleAsync(eventId, evt);
        await fx.OnCardTransactionAuthorized.HandleAsync(eventId, evt);

        fx.Db.Transactions.Count(t => t.Id == evt.CardAuthorizationId).Should().Be(1);
        fx.Db.Alerts.Count(a => a.ReferenceId == evt.CardAuthorizationId).Should().Be(1);
    }

    [Fact]
    public async Task AML13_FilterAlerts_ByRuleCodeScoreRangeAndDateRange()
    {
        using var fx = new AmlTestFixture();
        var c1 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Alpha Customer");
        var c2 = await fx.AddCustomerAsync(RiskLevel.MEDIUM, name: "Beta Customer");
        var c3 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Gamma Customer");

        var t0 = fx.Clock.UtcNow;
        // R1 only, LOW -> score 40 at t0
        var a1 = await fx.Screening.ScreenAsync(fx.BuildRequest(c1.CustomerId, amountEur: 16000.00m, country: "DE"));

        fx.Clock.Advance(TimeSpan.FromHours(2));
        var t1 = fx.Clock.UtcNow;
        // R1 only, MEDIUM -> score 60 at t1
        var a2 = await fx.Screening.ScreenAsync(fx.BuildRequest(c2.CustomerId, amountEur: 16000.00m, country: "DE"));

        fx.Clock.Advance(TimeSpan.FromHours(2));
        var t2 = fx.Clock.UtcNow;
        // R3 only, LOW -> score 70 at t2
        var a3 = await fx.Screening.ScreenAsync(fx.BuildRequest(c3.CustomerId, amountEur: 500.00m, country: "KP"));

        var byRuleR3 = await fx.Cases.GetAlertQueueAsync(ruleCode: "r3");
        byRuleR3.TotalItems.Should().Be(1);
        byRuleR3.Items.Should().ContainSingle().Which.Id.Should().Be(a3.AlertId!.Value);

        var byScoreRange = await fx.Cases.GetAlertQueueAsync(minScore: 50, maxScore: 65);
        byScoreRange.TotalItems.Should().Be(1);
        byScoreRange.Items.Should().ContainSingle().Which.Id.Should().Be(a2.AlertId!.Value);

        var byDateRange = await fx.Cases.GetAlertQueueAsync(from: t0.AddMinutes(30), to: t1.AddMinutes(30));
        byDateRange.TotalItems.Should().Be(1);
        byDateRange.Items.Should().ContainSingle().Which.Id.Should().Be(a2.AlertId!.Value);

        // Combine ruleCode + minScore -> excludes a1 (40) and a3 (R3)
        var combined = await fx.Cases.GetAlertQueueAsync(ruleCode: "R1", minScore: 55);
        combined.TotalItems.Should().Be(1);
        combined.Items.Should().ContainSingle().Which.Id.Should().Be(a2.AlertId!.Value);
    }

    [Fact]
    public async Task AML13_SearchAlerts_ByCustomerNameIbanAndAlertId()
    {
        using var fx = new AmlTestFixture();
        var c1 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Vilnius Logistics UAB");
        var c2 = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Kaunas Trade MB");

        var a1 = await fx.Screening.ScreenAsync(fx.BuildRequest(
            c1.CustomerId, amountEur: 16000.00m, country: "DE", counterpartyIban: "DE89370400440532013000"));
        var a2 = await fx.Screening.ScreenAsync(fx.BuildRequest(
            c2.CustomerId, amountEur: 500.00m, country: "IR", counterpartyIban: "LT601010012345678901"));

        var byName = await fx.Cases.GetAlertQueueAsync(q: "vilnius");
        byName.TotalItems.Should().Be(1);
        byName.Items.Should().ContainSingle().Which.Id.Should().Be(a1.AlertId!.Value);

        var byIban = await fx.Cases.GetAlertQueueAsync(q: "LT6010100123");
        byIban.TotalItems.Should().Be(1);
        byIban.Items.Should().ContainSingle().Which.Id.Should().Be(a2.AlertId!.Value);

        var byAlertId = await fx.Cases.GetAlertQueueAsync(q: a1.AlertId!.Value.ToString()[..12]);
        byAlertId.TotalItems.Should().Be(1);
        byAlertId.Items.Should().ContainSingle().Which.Id.Should().Be(a1.AlertId!.Value);
    }

    [Fact]
    public async Task AML13_FilterAlerts_InvalidScoreOrDateRange_Throws400ValidationError()
    {
        using var fx = new AmlTestFixture();

        var badScore = () => fx.Cases.GetAlertQueueAsync(minScore: 80, maxScore: 40);
        (await badScore.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");

        var outOfBounds = () => fx.Cases.GetAlertQueueAsync(maxScore: 150);
        (await outOfBounds.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");

        var badDates = () => fx.Cases.GetAlertQueueAsync(from: fx.Clock.UtcNow, to: fx.Clock.UtcNow.AddHours(-1));
        (await badDates.Should().ThrowAsync<EBankException>()).Which.Code.Should().Be("VALIDATION_ERROR");
    }

    [Fact]
    public async Task AML13_ControllerGetAlerts_ForwardsAllFilterParameters()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(RiskLevel.LOW, name: "Searchable Client");
        var screened = await fx.Screening.ScreenAsync(fx.BuildRequest(
            customer.CustomerId, amountEur: 500.00m, country: "KP", counterpartyIban: "DE44500105175407324931"));

        var controller = new AmlController(fx.Cases)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.Role, "COMPLIANCE"),
                        new Claim("sub", Guid.NewGuid().ToString())
                    ], "TestAuth"))
                }
            }
        };

        var actionResult = await controller.GetAlerts(
            status: "NEW",
            ruleCode: "R3",
            minScore: 70,
            maxScore: 100,
            from: fx.Clock.UtcNow.AddMinutes(-5),
            to: fx.Clock.UtcNow.AddMinutes(5),
            q: "DE44500105175407324931",
            sort: "-riskScore",
            page: 0,
            size: 50);

        var ok = actionResult.Result.Should().BeOfType<OkObjectResult>().Subject;
        var page = ok.Value.Should().BeOfType<AlertQueuePageDto>().Subject;
        page.TotalItems.Should().Be(1);
        page.Items.Should().ContainSingle().Which.Id.Should().Be(screened.AlertId!.Value);
    }
}

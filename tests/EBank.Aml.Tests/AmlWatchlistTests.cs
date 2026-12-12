using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;
using EBank.Aml.Domain;
using EBank.Kyc.Contracts.Enums;
using EBank.Kyc.Contracts.Events;
using FluentAssertions;

namespace EBank.Aml.Tests;

public sealed class AmlWatchlistTests
{
    [Fact]
    public void AML14_NormalizeName_StripsDiacriticsPunctuationAndExtraSpaces()
    {
        WatchlistMatcher.NormalizeName("  Sánctions,  Test-Company   Ltd.! ")
            .Should().Be("SANCTIONS TEST COMPANY LTD");

        WatchlistMatcher.NormalizeName("Ąžuolas Šė-Žąsis")
            .Should().Be("AZUOLAS SE ZASIS");
    }

    [Fact]
    public async Task AML14_SanctionsPerson_NameAndBirthDateMatch_PublishesHitAndUpdatesCustomer()
    {
        using var fx = new AmlTestFixture();
        var screeningId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        await fx.OnScreeningRequested.HandleAsync(Guid.NewGuid(), new ScreeningRequestedEvent(
            ScreeningId: screeningId,
            CaseId: Guid.NewGuid(),
            CustomerId: customerId,
            PartyRole: PartyRole.SUBJECT,
            SubjectType: SubjectType.INDIVIDUAL,
            Name: "Sánctions, Test-Person",
            BirthDate: new DateOnly(1970, 1, 1),
            PersonalCodeOrRegistrationNumber: "37001010001",
            CountryCode: "KP"));

        var completed = fx.EventBus.OfType<ScreeningCompletedEvent>().Should().ContainSingle().Subject;
        completed.ScreeningId.Should().Be(screeningId);
        completed.CustomerId.Should().Be(customerId);
        completed.Result.Should().Be(ScreeningResult.HIT);
        completed.MatchDetails.Should().ContainSingle().Which.Should().Be(
            new WatchlistMatchDetail(WatchlistType.SANCTIONS, "SANCTIONS TEST PERSON", WatchlistMatchType.NAME_AND_BIRTH_DATE));

        var customer = await fx.Db.Customers.FindAsync(customerId);
        customer.Should().NotBeNull();
        customer!.Name.Should().Be("Sánctions, Test-Person");
        customer.Type.Should().Be(AmlCustomerType.INDIVIDUAL);
        customer.IdentificationCode.Should().Be("37001010001");
    }

    [Fact]
    public async Task AML14_SanctionsPerson_DifferentBirthDate_PublishesClear()
    {
        using var fx = new AmlTestFixture();
        var customerId = Guid.NewGuid();

        await fx.OnScreeningRequested.HandleAsync(Guid.NewGuid(), new ScreeningRequestedEvent(
            ScreeningId: Guid.NewGuid(),
            CaseId: Guid.NewGuid(),
            CustomerId: customerId,
            PartyRole: PartyRole.SUBJECT,
            SubjectType: SubjectType.INDIVIDUAL,
            Name: "SANCTIONS TEST PERSON",
            BirthDate: new DateOnly(1985, 6, 15),
            PersonalCodeOrRegistrationNumber: "38506150001",
            CountryCode: "LT"));

        var completed = fx.EventBus.OfType<ScreeningCompletedEvent>().Should().ContainSingle().Subject;
        completed.Result.Should().Be(ScreeningResult.CLEAR);
        completed.MatchDetails.Should().BeEmpty();
    }

    [Fact]
    public async Task AML14_SanctionsCompany_NameAndCodeMatch_PublishesHitWithNameAndCode()
    {
        using var fx = new AmlTestFixture();
        var customerId = Guid.NewGuid();

        await fx.OnScreeningRequested.HandleAsync(Guid.NewGuid(), new ScreeningRequestedEvent(
            ScreeningId: Guid.NewGuid(),
            CaseId: Guid.NewGuid(),
            CustomerId: customerId,
            PartyRole: PartyRole.SUBJECT,
            SubjectType: SubjectType.LEGAL_ENTITY,
            Name: "Sanctions Test Company, Ltd.",
            BirthDate: null,
            PersonalCodeOrRegistrationNumber: "test-0001",
            CountryCode: "IR"));

        var completed = fx.EventBus.OfType<ScreeningCompletedEvent>().Should().ContainSingle().Subject;
        completed.Result.Should().Be(ScreeningResult.HIT);
        completed.MatchDetails.Should().ContainSingle().Which.Should().Be(
            new WatchlistMatchDetail(WatchlistType.SANCTIONS, "SANCTIONS TEST COMPANY LTD", WatchlistMatchType.NAME_AND_CODE));

        var customer = await fx.Db.Customers.FindAsync(customerId);
        customer!.Type.Should().Be(AmlCustomerType.LEGAL_ENTITY);
        customer.IdentificationCode.Should().Be("test-0001");
    }

    [Fact]
    public async Task AML14_NameOnlyMatch_WhenOptionalFieldsOmitted_StillPublishesHit()
    {
        using var fx = new AmlTestFixture();

        await fx.OnScreeningRequested.HandleAsync(Guid.NewGuid(), new ScreeningRequestedEvent(
            ScreeningId: Guid.NewGuid(),
            CaseId: Guid.NewGuid(),
            CustomerId: Guid.NewGuid(),
            PartyRole: PartyRole.UBO,
            SubjectType: SubjectType.INDIVIDUAL,
            Name: "PEP   test-person",
            BirthDate: null,
            PersonalCodeOrRegistrationNumber: string.Empty,
            CountryCode: "LT"));

        var completed = fx.EventBus.OfType<ScreeningCompletedEvent>().Should().ContainSingle().Subject;
        completed.Result.Should().Be(ScreeningResult.HIT);
        completed.MatchDetails.Should().ContainSingle().Which.Should().Be(
            new WatchlistMatchDetail(WatchlistType.PEP, "PEP TEST PERSON", WatchlistMatchType.NAME_ONLY));
    }

    [Fact]
    public async Task AML14_NonSubjectPartyRole_DoesNotOverwriteCustomer_AndDuplicateEventIsIgnored()
    {
        using var fx = new AmlTestFixture();
        var customer = await fx.AddCustomerAsync(name: "Original Company UAB");
        var eventId = Guid.NewGuid();
        var evt = new ScreeningRequestedEvent(
            ScreeningId: Guid.NewGuid(),
            CaseId: Guid.NewGuid(),
            CustomerId: customer.CustomerId,
            PartyRole: PartyRole.REPRESENTATIVE,
            SubjectType: SubjectType.INDIVIDUAL,
            Name: "Jonas Rep",
            BirthDate: new DateOnly(1980, 2, 2),
            PersonalCodeOrRegistrationNumber: "38002020001",
            CountryCode: "LT");

        await fx.OnScreeningRequested.HandleAsync(eventId, evt);
        await fx.OnScreeningRequested.HandleAsync(eventId, evt); // duplicate eventId

        fx.EventBus.OfType<ScreeningCompletedEvent>().Should().HaveCount(1);
        fx.EventBus.OfType<ScreeningCompletedEvent>()[0].Result.Should().Be(ScreeningResult.CLEAR);

        var persisted = await fx.Db.Customers.FindAsync(customer.CustomerId);
        persisted!.Name.Should().Be("Original Company UAB");
    }
}

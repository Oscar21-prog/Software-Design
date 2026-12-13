using EBank.Cbs.Domain;
using FluentAssertions;

namespace EBank.Cbs.Tests;

public sealed class IbanTests
{
    [Fact]
    public void BR01_GeneratedIban_IsLithuanian20CharactersWithValidCheckDigits()
    {
        for (var i = 0; i < 50; i++)
        {
            var iban = Iban.Generate(() => Random.Shared.Next(10));
            iban.Should().StartWith("LT").And.HaveLength(20);
            iban[2..].All(char.IsAsciiDigit).Should().BeTrue();
            Iban.IsValid(iban).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData("DE89370400440532013000")]
    [InlineData("LT12 1000 0111 0100 1000")]
    [InlineData("GB29NWBK60161331926819")]
    [InlineData("IR710570029971601460641001")] // high-risk country (AML R3) must still be a valid destination
    public void BR01_KnownValidIbans_AreAccepted(string iban) =>
        Iban.IsValid(iban).Should().BeTrue();

    [Theory]
    [InlineData("DE89370400440532013001")] // wrong check digits
    [InlineData("LT1210000111010010001")]  // wrong length for LT
    [InlineData("XX89370400440532013000")] // unknown country
    [InlineData("")]
    public void BR01_InvalidIbans_AreRejected(string iban) =>
        Iban.IsValid(iban).Should().BeFalse();

    [Fact]
    public void BR11_CounterpartyCountry_IsTheIbanPrefix() =>
        Iban.CountryOf("de89370400440532013000").Should().Be("DE");
}

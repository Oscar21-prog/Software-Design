using System.Numerics;
using System.Text;

namespace EBank.Cbs.Domain;

/// <summary>BR-01: generation of the bank's own LT IBANs and validation of beneficiary IBANs (mod-97).</summary>
public static class Iban
{
    /// <summary>Bank code used in the bank's own IBANs (LTkk BBBBB AAAAAAAAAAA).</summary>
    public const string BankCode = "70000";

    // IBAN length per country (SEPA countries and common SWIFT destinations). IR is listed so a payment to a
    // high-risk country (AML rule R3, AmlConfig high-risk list KP and IR) reaches AML screening; KP has no IBAN.
    private static readonly Dictionary<string, int> Lengths = new()
    {
        ["AD"] = 24, ["AT"] = 20, ["BE"] = 16, ["BG"] = 22, ["CH"] = 21, ["CY"] = 28, ["CZ"] = 24,
        ["DE"] = 22, ["DK"] = 18, ["EE"] = 20, ["ES"] = 24, ["FI"] = 18, ["FR"] = 27, ["GB"] = 22,
        ["GI"] = 23, ["GR"] = 27, ["HR"] = 21, ["HU"] = 28, ["IE"] = 22, ["IS"] = 26, ["IT"] = 27,
        ["LI"] = 21, ["LT"] = 20, ["LU"] = 20, ["LV"] = 21, ["MC"] = 27, ["MT"] = 31, ["NL"] = 18,
        ["NO"] = 15, ["PL"] = 28, ["PT"] = 25, ["RO"] = 24, ["SE"] = 24, ["SI"] = 19, ["SK"] = 24,
        ["SM"] = 27, ["VA"] = 22, ["AE"] = 23, ["GE"] = 22, ["IL"] = 23, ["SA"] = 24, ["TR"] = 26,
        ["UA"] = 29, ["IR"] = 26
    };

    /// <summary>Creates "LT" + 2 check digits + bank code + 11 account digits (20 characters).</summary>
    public static string Generate(Func<int> nextDigit)
    {
        var sb = new StringBuilder(BankCode);
        for (var i = 0; i < 11; i++) sb.Append(nextDigit());
        var bban = sb.ToString();
        var check = 98 - Mod97(bban + "LT00");
        return $"LT{check:D2}{bban}";
    }

    public static string Normalize(string iban) => iban.Replace(" ", string.Empty).ToUpperInvariant();

    public static bool IsValid(string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban)) return false;
        var value = Normalize(iban);
        if (value.Length < 15 || value.Length > 34) return false;
        if (!value.All(char.IsAsciiLetterOrDigit)) return false;
        if (!Lengths.TryGetValue(value[..2], out var length) || value.Length != length) return false;
        if (!char.IsAsciiDigit(value[2]) || !char.IsAsciiDigit(value[3])) return false;
        return Mod97(value[4..] + value[..4]) == 1;
    }

    /// <summary>BR-11: counterparty country is the IBAN prefix.</summary>
    public static string CountryOf(string iban) => Normalize(iban)[..2];

    private static int Mod97(string rearranged)
    {
        var digits = new StringBuilder();
        foreach (var c in rearranged)
            digits.Append(char.IsAsciiLetter(c) ? (c - 'A' + 10).ToString() : c.ToString());
        return (int)(BigInteger.Parse(digits.ToString()) % 97);
    }
}

using System.Globalization;
using System.Text;
using EBank.Aml.Contracts.Enums;
using EBank.Aml.Contracts.Events;

namespace EBank.Aml.Domain;

/// <summary>
/// Pure domain watchlist matcher (AML-14; spec §11.7.1, §11.8.3).
/// Normalises names (upper case, no diacritics, no punctuation, single spaces) and matches
/// against SANCTIONS and PEP entries.
/// </summary>
public static class WatchlistMatcher
{
    public static string NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var decomposed = raw.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsLetterOrDigit(ch))
            {
                // Handle special Latin letters that do not decompose in FormD (e.g., Ł/ł -> L).
                var mapped = ch switch
                {
                    'Ł' or 'ł' => 'L',
                    'Đ' or 'đ' => 'D',
                    'Ø' or 'ø' => 'O',
                    _ => char.ToUpperInvariant(ch)
                };
                sb.Append(mapped);
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;

        return sb.ToString();
    }

    public static IReadOnlyList<WatchlistMatchDetail> Match(
        string name,
        DateOnly? birthDate,
        string? identificationCode,
        IEnumerable<WatchlistEntry> entries)
    {
        var normalizedInputName = NormalizeName(name);
        if (normalizedInputName.Length == 0)
            return [];

        var normalizedInputCode = NormalizeCode(identificationCode);
        var matches = new List<WatchlistMatchDetail>();

        foreach (var entry in entries)
        {
            if (!string.Equals(normalizedInputName, NormalizeName(entry.Name), StringComparison.Ordinal))
                continue;

            // Spec §11.7.1: when both sides have a birth date or an identification code, those must be equal too.
            var bothHaveBirthDate = birthDate.HasValue && entry.BirthDate.HasValue;
            if (bothHaveBirthDate && birthDate!.Value != entry.BirthDate!.Value)
                continue;

            var normalizedEntryCode = NormalizeCode(entry.IdentificationCode);
            var bothHaveCode = normalizedInputCode is not null && normalizedEntryCode is not null;
            if (bothHaveCode && !string.Equals(normalizedInputCode, normalizedEntryCode, StringComparison.OrdinalIgnoreCase))
                continue;

            var matchType = bothHaveCode
                ? WatchlistMatchType.NAME_AND_CODE
                : bothHaveBirthDate
                    ? WatchlistMatchType.NAME_AND_BIRTH_DATE
                    : WatchlistMatchType.NAME_ONLY;

            matches.Add(new WatchlistMatchDetail(entry.ListType, entry.Name, matchType));
        }

        return matches;
    }

    private static string? NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        return code.Trim();
    }
}

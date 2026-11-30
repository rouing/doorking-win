using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Doorking.Core.Domain;

/// <summary>
/// Cryptographically random 4-digit keypad entry code generator and weak-pattern validator.
/// Mirrors <c>api/src/entry-codes.ts</c>.
/// </summary>
public static partial class EntryCodeHelper
{
    private static readonly HashSet<string> WeakCodes = new(StringComparer.Ordinal)
    {
        "0001", "1000", "2000", "2580", "0852", "1999", "1230", "4321", "1357", "2468",
    };

    [GeneratedRegex(@"^\d{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex FourDigitsRegex();

    [GeneratedRegex(@"\D+", RegexOptions.CultureInvariant)]
    private static partial Regex NonDigitsRegex();

    /// <summary>
    /// Returns <see langword="true"/> when a 4-digit entry code is weak or predictable
    /// (all same digit, repeated pairs, palindromes, sequential runs, years 2000–2035, or keypad column patterns).
    /// </summary>
    public static bool IsWeakEntryCode(string? code)
    {
        if (string.IsNullOrEmpty(code) || !FourDigitsRegex().IsMatch(code))
        {
            return true;
        }

        if (WeakCodes.Contains(code))
        {
            return true;
        }

        if (code[0] == code[1] && code[1] == code[2] && code[2] == code[3])
        {
            return true;
        }

        if (code[0] == code[2] && code[1] == code[3])
        {
            return true;
        }

        if (code[0] == code[1] && code[2] == code[3])
        {
            return true;
        }

        if (code[0] == code[3] && code[1] == code[2])
        {
            return true;
        }

        var d0 = code[0] - '0';
        var d1 = code[1] - '0';
        var d2 = code[2] - '0';
        var d3 = code[3] - '0';

        var ascending = d1 == d0 + 1 && d2 == d1 + 1 && d3 == d2 + 1;
        var descending = d1 == d0 - 1 && d2 == d1 - 1 && d3 == d2 - 1;
        if (ascending || descending)
        {
            return true;
        }

        var numeric = int.Parse(code, CultureInfo.InvariantCulture);
        return numeric is >= 2000 and <= 2035;
    }

    /// <summary>
    /// Generates a cryptographically random 4-digit entry code avoiding <paramref name="existingCodes"/>
    /// and weak/predictable patterns.
    /// </summary>
    public static string GenerateSafeEntryCode(IEnumerable<string> existingCodes)
    {
        ArgumentNullException.ThrowIfNull(existingCodes);

        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in existingCodes)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var digits = NonDigitsRegex().Replace(raw, string.Empty);
            if (digits.Length > 0)
            {
                taken.Add(digits.PadLeft(4, '0'));
            }
        }

        for (var attempt = 0; attempt < 500; attempt++)
        {
            var candidate = RandomNumberGenerator.GetInt32(0, 10_000).ToString("D4", CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate) && !IsWeakEntryCode(candidate))
            {
                return candidate;
            }
        }

        for (var n = 0; n < 10_000; n++)
        {
            var candidate = n.ToString("D4", CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate) && !IsWeakEntryCode(candidate))
            {
                return candidate;
            }
        }

        for (var n = 0; n < 10_000; n++)
        {
            var candidate = n.ToString("D4", CultureInfo.InvariantCulture);
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No unused 4-digit entry codes remain.");
    }
}

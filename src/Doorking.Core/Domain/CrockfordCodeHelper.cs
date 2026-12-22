namespace Doorking.Core.Domain;

public static class CrockfordCodeHelper
{
    public static string FormatPartial(string? raw)
    {
        Span<char> formatted = stackalloc char[9];
        var length = 0;
        foreach (var character in raw.AsSpan())
        {
            if (!char.IsAsciiLetterOrDigit(character))
            {
                continue;
            }

            Append(formatted, ref length, character);
            if (length == formatted.Length)
            {
                break;
            }
        }

        return new string(formatted[..length]);
    }

    public static string? Normalize(string? raw)
    {
        var text = raw.AsSpan().Trim();
        if (text.Length != 8 && (text.Length != 9 || text[4] != '-'))
        {
            return null;
        }

        Span<char> formatted = stackalloc char[9];
        var length = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (index == 4 && text.Length == 9)
            {
                continue;
            }

            var character = char.ToUpperInvariant(text[index]);
            if (!char.IsAscii(text[index]) || !IsSymbol(character))
            {
                return null;
            }

            Append(formatted, ref length, character);
        }

        return new string(formatted);
    }

    public static bool IsCanonical(string? text)
    {
        if (text is not { Length: 9 } || text[4] != '-')
        {
            return false;
        }

        for (var index = 0; index < text.Length; index++)
        {
            if (index != 4 && !IsSymbol(text[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSymbol(char character) =>
        char.IsAsciiDigit(character) || character is >= 'A' and <= 'Z' and not ('I' or 'L' or 'O' or 'U');

    private static void Append(Span<char> formatted, ref int length, char character)
    {
        if (length == 4)
        {
            formatted[length++] = '-';
        }

        formatted[length++] = char.ToUpperInvariant(character);
    }
}

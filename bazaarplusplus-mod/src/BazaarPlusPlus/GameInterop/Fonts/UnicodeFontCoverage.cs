#nullable enable
namespace BazaarPlusPlus.GameInterop.Fonts;

internal static class UnicodeFontCoverage
{
    internal static bool ContainsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        foreach (var character in text)
            if (
                (character >= '\u3400' && character <= '\u9FFF')
                || (character >= '\uF900' && character <= '\uFAFF')
                || IsHangul(character)
            )
                return true;

        return false;
    }

    internal static bool ContainsHangul(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        foreach (var character in text)
            if (IsHangul(character))
                return true;

        return false;
    }

    // Jamo, compatibility jamo and precomposed syllables: the ranges Korean UI text uses.
    private static bool IsHangul(char character) =>
        (character >= '\u1100' && character <= '\u11FF')
        || (character >= '\u3130' && character <= '\u318F')
        || (character >= '\uAC00' && character <= '\uD7A3');

    internal static bool TryFindMissingCodePoint(
        string? text,
        Func<char, bool> hasCharacter,
        out int missingCodePoint
    )
    {
        if (hasCharacter == null)
            throw new ArgumentNullException(nameof(hasCharacter));

        missingCodePoint = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsHighSurrogate(character))
            {
                missingCodePoint =
                    index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
                        ? char.ConvertToUtf32(character, text[index + 1])
                        : character;
                return true;
            }

            if (char.IsLowSurrogate(character) || !hasCharacter(character))
            {
                missingCodePoint = character;
                return true;
            }
        }

        return false;
    }
}

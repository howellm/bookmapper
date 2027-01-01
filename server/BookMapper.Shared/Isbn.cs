namespace BookMapper.Shared;

/// <summary>
/// Validation and conversion for ISBN-10, ISBN-13 and the EAN-13 ("Bookland") barcodes printed on books.
/// A port of the iOS app's ISBN.swift, so both clients normalize codes the same way.
/// </summary>
public static class Isbn
{
    /// <summary>Keeps only digits and X, so "978-0-14-032872-1" becomes "9780140328721".</summary>
    public static string Clean(string? raw) =>
        new((raw ?? "").ToUpperInvariant().Where(c => char.IsAsciiDigit(c) || c == 'X').ToArray());

    /// <summary>The canonical ISBN-13 for any valid ISBN-10 or ISBN-13, or null when the code isn't an ISBN.</summary>
    public static string? Normalize(string? raw)
    {
        var code = Clean(raw);
        if (IsValidIsbn13(code)) return code;
        if (IsValidIsbn10(code)) return Isbn13FromIsbn10(code);
        return null;
    }

    public static bool IsValidIsbn13(string code) =>
        code.Length == 13 && code.All(char.IsAsciiDigit) && (code.StartsWith("978") || code.StartsWith("979"))
        && WeightedSum13(code) % 10 == 0;

    public static bool IsValidIsbn10(string code)
    {
        if (code.Length != 10) return false;
        var sum = 0;
        for (var i = 0; i < 10; i++)
        {
            int value;
            if (char.IsAsciiDigit(code[i])) value = code[i] - '0';
            else if (code[i] == 'X' && i == 9) value = 10;
            else return false;
            sum += value * (10 - i);
        }
        return sum % 11 == 0;
    }

    public static string Isbn13FromIsbn10(string code)
    {
        var core = "978" + code[..9];
        var check = (10 - WeightedSum13(core) % 10) % 10;
        return core + check;
    }

    /// <summary>Only 978-prefixed ISBN-13s have an ISBN-10 equivalent.</summary>
    public static string? Isbn10FromIsbn13(string code)
    {
        if (code.Length != 13 || !code.StartsWith("978")) return null;
        var core = code[3..12];
        var sum = 0;
        for (var i = 0; i < 9; i++) sum += (core[i] - '0') * (10 - i);
        var check = (11 - sum % 11) % 11;
        return core + (check == 10 ? "X" : check.ToString());
    }

    private static int WeightedSum13(string digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++) sum += (digits[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return sum;
    }
}

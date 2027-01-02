using System.Text.RegularExpressions;

namespace BookMapper.Shared;

/// <summary>Validation shared by the API (which enforces it) and the web app (which shows it in forms).</summary>
public static partial class BookRules
{
    /// <summary>Plenty for a demo, and small enough that a flood of accounts can't fill the free database.</summary>
    public const int MaxBooksPerUser = 500;
    public const int MaxChangesPerSync = 500;

    /// <summary>Returns field name → messages, empty when valid. ISBNs are only length-checked, because the
    /// iOS app lets people keep an ISBN "as typed" even when it fails the checksum.</summary>
    public static Dictionary<string, string[]> Validate(BookFields book, bool isDeleted = false)
    {
        var errors = new Dictionary<string, string[]>();
        void Check(bool ok, string field, string message)
        {
            if (!ok) errors[field] = [message];
        }

        if (!isDeleted) Check(!string.IsNullOrWhiteSpace(book.Title), nameof(book.Title), "A title is required.");
        Check(book.Title.Length <= 500, nameof(book.Title), "Title must be 500 characters or fewer.");
        Check(book.Subtitle.Length <= 500, nameof(book.Subtitle), "Subtitle must be 500 characters or fewer.");
        Check(book.Isbn13.Length <= 20, nameof(book.Isbn13), "ISBN must be 20 characters or fewer.");
        Check(book.Isbn10.Length <= 20, nameof(book.Isbn10), "ISBN must be 20 characters or fewer.");
        Check(book.Authors.Count <= 20 && book.Authors.All(a => a.Length <= 200), nameof(book.Authors),
            "Up to 20 authors of 200 characters each.");
        Check(book.Publisher.Length <= 200, nameof(book.Publisher), "Publisher must be 200 characters or fewer.");
        Check(book.PublishedDate.Length <= 50, nameof(book.PublishedDate), "Published date must be 50 characters or fewer.");
        Check(book.PageCount is null or (> 0 and <= 100_000), nameof(book.PageCount), "Pages must be between 1 and 100,000.");
        Check(book.CoverUrl is null || (book.CoverUrl.Length <= 1000
                && Uri.TryCreate(book.CoverUrl, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"),
            nameof(book.CoverUrl), "Cover must be a web address (https://…).");
        Check(book.Subjects.Count <= 30 && book.Subjects.All(s => s.Length <= 200), nameof(book.Subjects),
            "Up to 30 subjects of 200 characters each.");
        Check(book.Summary.Length <= 10_000, nameof(book.Summary), "Summary must be 10,000 characters or fewer.");
        Check(book.Notes.Length <= 5_000, nameof(book.Notes), "Notes must be 5,000 characters or fewer.");
        Check(book.Source.Length <= 50, nameof(book.Source), "Source must be 50 characters or fewer.");
        return errors;
    }
}

public static partial class HandleRules
{
    public const string Description = "3–30 lowercase letters, numbers or dashes, starting and ending with a letter or number.";

    private static readonly HashSet<string> Reserved =
        ["admin", "api", "app", "bookmapper", "help", "login", "logout", "register", "settings", "support", "u", "www"];

    public static string Normalize(string handle) => handle.Trim().ToLowerInvariant();

    public static bool IsValid(string handle) => HandlePattern().IsMatch(handle) && !Reserved.Contains(handle);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,28}[a-z0-9]$")]
    private static partial Regex HandlePattern();
}

/// <summary>The shared account behind "Try the demo". It has no password: the API signs people in to it
/// through POST /api/auth/demo, and it can't change its settings or be deleted.</summary>
public static class DemoAccount
{
    public const string Email = "demo@bookmapper.example";

    /// <summary>Lower than <see cref="BookRules.MaxBooksPerUser"/>, because everyone shares this library.</summary>
    public const int MaxBooks = 250;
}

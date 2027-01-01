using System.Text.Json.Serialization;

namespace BookMapper.Shared;

/// <summary>The fields a person can edit on a book. Used as the request body for creating or updating one.</summary>
public class BookFields
{
    public string Isbn13 { get; set; } = "";
    public string Isbn10 { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public List<string> Authors { get; set; } = [];
    public string Publisher { get; set; } = "";
    public string PublishedDate { get; set; } = "";
    public int? PageCount { get; set; }
    public string? CoverUrl { get; set; }
    public List<string> Subjects { get; set; } = [];
    public string Summary { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Where the data came from: "Open Library", "Google Books" or "Manual".</summary>
    public string Source { get; set; } = "";

    [JsonIgnore]
    public string FullTitle => string.IsNullOrEmpty(Subtitle) ? Title : $"{Title}: {Subtitle}";
    [JsonIgnore]
    public string AuthorsDisplay => string.Join(", ", Authors);

    [JsonIgnore]
    /// <summary>Year pulled from dates like "October 1, 1988" or "1988-10-01".</summary>
    public string PublishedYear =>
        System.Text.RegularExpressions.Regex.Match(PublishedDate, @"\d{4}") is { Success: true } m ? m.Value : PublishedDate;

    public void CopyFieldsFrom(BookFields other)
    {
        Isbn13 = other.Isbn13;
        Isbn10 = other.Isbn10;
        Title = other.Title;
        Subtitle = other.Subtitle;
        Authors = [.. other.Authors];
        Publisher = other.Publisher;
        PublishedDate = other.PublishedDate;
        PageCount = other.PageCount;
        CoverUrl = other.CoverUrl;
        Subjects = [.. other.Subjects];
        Summary = other.Summary;
        Notes = other.Notes;
        Source = other.Source;
    }
}

/// <summary>A book as stored on the server, including sync metadata.</summary>
public sealed class BookDto : BookFields
{
    /// <summary>Created by the client (the iOS app or the web), so a book keeps one identity offline and online.</summary>
    public Guid Id { get; set; }
    public DateTimeOffset DateAdded { get; set; }
    /// <summary>When the book was last edited. The newest edit wins when two devices change the same book.</summary>
    public DateTimeOffset UpdatedAt { get; set; }
    /// <summary>True for a deleted book, sent so other devices remove it too.</summary>
    public bool IsDeleted { get; set; }
}

public sealed class SyncRequest
{
    /// <summary>The cursor from the previous sync, or 0 for a first sync.</summary>
    public long Since { get; set; }
    /// <summary>Books created, edited or deleted on this device since its last sync.</summary>
    public List<BookDto> Changes { get; set; } = [];
}

public sealed class SyncResponse
{
    /// <summary>Send this back as <see cref="SyncRequest.Since"/> next time.</summary>
    public long Cursor { get; set; }
    /// <summary>Every book that changed since the request's cursor, deletions included.</summary>
    public List<BookDto> Changes { get; set; } = [];
}

public sealed class ProfileDto
{
    public string Email { get; set; } = "";
    public string? Handle { get; set; }
    public bool ShelfPublic { get; set; }
    public int BookCount { get; set; }
}

public sealed class UpdateProfileRequest
{
    public string? Handle { get; set; }
    public bool ShelfPublic { get; set; }
}

/// <summary>A book on a public shelf. Private notes are never included.</summary>
public sealed class ShelfBookDto
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public List<string> Authors { get; set; } = [];
    public string Isbn13 { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string PublishedDate { get; set; } = "";
    public int? PageCount { get; set; }
    public string? CoverUrl { get; set; }
    public List<string> Subjects { get; set; } = [];
    public string Summary { get; set; } = "";
    public DateTimeOffset DateAdded { get; set; }
}

public sealed class ShelfDto
{
    public string Handle { get; set; } = "";
    public List<ShelfBookDto> Books { get; set; } = [];
}

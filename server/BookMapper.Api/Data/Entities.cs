using BookMapper.Shared;
using Microsoft.AspNetCore.Identity;

namespace BookMapper.Api.Data;

public sealed class AppUser : IdentityUser
{
    /// <summary>Lowercase name used in the public shelf URL (/u/{handle}). Null until the person picks one.</summary>
    public string? Handle { get; set; }
    public bool ShelfPublic { get; set; }

    /// <summary>
    /// Incremented on every book write and stamped onto the written book as <see cref="Book.Version"/>.
    /// It is a concurrency token, so two simultaneous syncs for one person can't hand out the same version;
    /// the loser retries. Clients page through changes with it instead of timestamps, which avoids clock skew.
    /// </summary>
    public long SyncVersion { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Kept by a purge: the demo account and any others flagged as real. See Admin/AccountCommands.</summary>
    public bool KeepOnPurge { get; set; }
}

public sealed class Book
{
    /// <summary>Chosen by the client. The key is (UserId, Id), so one person can never touch another's book.</summary>
    public Guid Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }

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
    public string Source { get; set; } = "";

    public DateTime DateAdded { get; set; }
    /// <summary>When the book was last edited, by the editing device's clock. Decides which edit wins.</summary>
    public DateTime UpdatedAt { get; set; }
    /// <summary>Set for deleted books, which are kept as tombstones so the deletion reaches every device.</summary>
    public DateTime? DeletedAt { get; set; }
    /// <summary>The owner's <see cref="AppUser.SyncVersion"/> at the time of this book's last write.</summary>
    public long Version { get; set; }

    public void Apply(BookFields f)
    {
        Isbn13 = f.Isbn13.Trim();
        Isbn10 = f.Isbn10.Trim();
        Title = f.Title.Trim();
        Subtitle = f.Subtitle.Trim();
        Authors = f.Authors.Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        Publisher = f.Publisher.Trim();
        PublishedDate = f.PublishedDate.Trim();
        PageCount = f.PageCount;
        CoverUrl = string.IsNullOrWhiteSpace(f.CoverUrl) ? null : f.CoverUrl.Trim();
        Subjects = f.Subjects.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        Summary = f.Summary.Trim();
        Notes = f.Notes.Trim();
        Source = f.Source.Trim();
    }

    public BookDto ToDto()
    {
        var dto = new BookDto
        {
            Id = Id,
            DateAdded = DateAdded,
            UpdatedAt = UpdatedAt,
            IsDeleted = DeletedAt is not null,
        };
        dto.CopyFieldsFrom(new BookFields
        {
            Isbn13 = Isbn13, Isbn10 = Isbn10, Title = Title, Subtitle = Subtitle, Authors = Authors,
            Publisher = Publisher, PublishedDate = PublishedDate, PageCount = PageCount, CoverUrl = CoverUrl,
            Subjects = Subjects, Summary = Summary, Notes = Notes, Source = Source,
        });
        return dto;
    }

    public ShelfBookDto ToShelfDto() => new()
    {
        Title = Title, Subtitle = Subtitle, Authors = Authors, Isbn13 = Isbn13, Publisher = Publisher,
        PublishedDate = PublishedDate, PageCount = PageCount, CoverUrl = CoverUrl, Subjects = Subjects,
        Summary = Summary, DateAdded = DateAdded,
    };
}

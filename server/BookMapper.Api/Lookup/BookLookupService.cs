using System.Text.Json;
using System.Text.Json.Serialization;
using BookMapper.Shared;
using Microsoft.Extensions.Caching.Memory;

namespace BookMapper.Api.Lookup;

public sealed class LookupUnavailableException(Exception inner)
    : Exception("Couldn't reach the book databases. Try again in a moment.", inner);

public sealed class LookupOptions
{
    /// <summary>Optional. Keyless Google Books requests share a global quota that is often used up.</summary>
    public string GoogleBooksApiKey { get; set; } = "";
}

/// <summary>
/// Looks books up in Open Library and Google Books at the same time and merges the two results.
/// The same approach as the iOS app's BookLookupService, so the web and the phone find the same data.
/// </summary>
public sealed class BookLookupService(HttpClient http, IMemoryCache cache, Microsoft.Extensions.Options.IOptions<LookupOptions> options)
{
    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly JsonSerializerOptions CamelCase = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(12);

    /// <summary>Returns null when neither source knows the ISBN. Throws only when both sources failed.</summary>
    public Task<BookFields?> LookupAsync(string isbn13, CancellationToken ct) =>
        cache.GetOrCreateAsync($"isbn:{isbn13}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheFor;
            var (ol, gb) = await BothAsync(() => OpenLibraryEditionAsync(isbn13, ct), () => GoogleBooksVolumeAsync(isbn13, ct));

            var candidates = new[] { ol, gb }.Where(c => c is not null).Select(c => c!).ToList();
            if (candidates.Count == 0) return null;
            var result = candidates[0];
            foreach (var other in candidates.Skip(1)) FillGaps(result, other);
            // The ISBN asked for is authoritative for the copy in hand.
            result.Isbn13 = isbn13;
            if (result.Isbn10.Length == 0) result.Isbn10 = Isbn.Isbn10FromIsbn13(isbn13) ?? "";
            return result;
        });

    public async Task<List<BookFields>> SearchAsync(string title, string author, CancellationToken ct)
    {
        title = title.Trim();
        author = author.Trim();
        if (title.Length == 0 && author.Length == 0) return [];

        return await cache.GetOrCreateAsync($"search:{title.ToLowerInvariant()}|{author.ToLowerInvariant()}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheFor;
            var (ol, gb) = await BothAsync(() => OpenLibrarySearchAsync(title, author, ct), () => GoogleBooksSearchAsync(title, author, ct));
            var seen = new HashSet<string>();
            return (ol ?? []).Concat(gb ?? [])
                .Where(b => b.Title.Length > 0 && seen.Add(b.Isbn13.Length > 0
                    ? b.Isbn13
                    : $"{b.Title.ToLowerInvariant()}|{b.Authors.FirstOrDefault()?.ToLowerInvariant()}"))
                .ToList();
        }) ?? [];
    }

    /// <summary>Runs both sources in parallel. A source that fails counts as "no result"; both failing is an outage.</summary>
    private static async Task<(T? A, T? B)> BothAsync<T>(Func<Task<T?>> a, Func<Task<T?>> b) where T : class
    {
        var ta = a();
        var tb = b();
        try { await Task.WhenAll(ta, tb); } catch { /* inspected below */ }
        if (ta.IsFaulted && tb.IsFaulted) throw new LookupUnavailableException(ta.Exception!.InnerException!);
        return (ta.IsCompletedSuccessfully ? ta.Result : null, tb.IsCompletedSuccessfully ? tb.Result : null);
    }

    /// <summary>Open Library mixes machine tags ("nyt:combined-print…", "genre:fantasy") into subjects; keep the readable ones.</summary>
    private static List<string> CleanSubjects(IEnumerable<string>? subjects) =>
        (subjects ?? []).Where(s => !s.Contains(':')).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();

    private static void FillGaps(BookFields target, BookFields other)
    {
        if (target.Isbn10.Length == 0) target.Isbn10 = other.Isbn10;
        if (target.Title.Length == 0) target.Title = other.Title;
        if (target.Subtitle.Length == 0) target.Subtitle = other.Subtitle;
        if (target.Authors.Count == 0) target.Authors = other.Authors;
        if (target.Publisher.Length == 0) target.Publisher = other.Publisher;
        if (target.PublishedDate.Length == 0) target.PublishedDate = other.PublishedDate;
        target.PageCount ??= other.PageCount;
        target.CoverUrl ??= other.CoverUrl;
        if (target.Subjects.Count == 0) target.Subjects = other.Subjects;
        if (target.Summary.Length == 0) target.Summary = other.Summary;
    }

    // Open Library

    private async Task<BookFields?> OpenLibraryEditionAsync(string isbn, CancellationToken ct)
    {
        var url = $"https://openlibrary.org/api/books?bibkeys=ISBN:{isbn}&format=json&jscmd=data";
        var response = await GetAsync<Dictionary<string, OLEdition>>(url, SnakeCase, ct);
        if (response?.Values.FirstOrDefault() is not { Title: not null } e) return null;
        return new BookFields
        {
            Isbn13 = e.Identifiers?.Isbn13?.FirstOrDefault() ?? isbn,
            Isbn10 = e.Identifiers?.Isbn10?.FirstOrDefault() ?? "",
            Title = e.Title,
            Subtitle = e.Subtitle ?? "",
            Authors = e.Authors?.Select(a => a.Name).ToList() ?? [],
            Publisher = e.Publishers?.FirstOrDefault()?.Name ?? "",
            PublishedDate = e.PublishDate ?? "",
            PageCount = e.NumberOfPages,
            CoverUrl = e.Cover?.Large ?? e.Cover?.Medium,
            Subjects = CleanSubjects(e.Subjects?.Select(s => s.Name)),
            Source = "Open Library",
        };
    }

    private async Task<List<BookFields>?> OpenLibrarySearchAsync(string title, string author, CancellationToken ct)
    {
        var query = "limit=20&fields=title,subtitle,author_name,first_publish_year,isbn,publisher,cover_i,number_of_pages_median,subject";
        if (title.Length > 0) query += "&title=" + Uri.EscapeDataString(title);
        if (author.Length > 0) query += "&author=" + Uri.EscapeDataString(author);
        var response = await GetAsync<OLSearch>($"https://openlibrary.org/search.json?{query}", SnakeCase, ct);
        return response?.Docs.Select(d =>
        {
            var isbn13 = d.Isbn?.Select(Isbn.Normalize).FirstOrDefault(i => i is not null) ?? "";
            return new BookFields
            {
                Isbn13 = isbn13,
                Isbn10 = Isbn.Isbn10FromIsbn13(isbn13) ?? "",
                Title = d.Title ?? "",
                Subtitle = d.Subtitle ?? "",
                Authors = d.AuthorName ?? [],
                Publisher = d.Publisher?.FirstOrDefault() ?? "",
                PublishedDate = d.FirstPublishYear?.ToString() ?? "",
                PageCount = d.NumberOfPagesMedian,
                CoverUrl = d.CoverI is { } id ? $"https://covers.openlibrary.org/b/id/{id}-L.jpg" : null,
                Subjects = CleanSubjects(d.Subject),
                Source = "Open Library",
            };
        }).ToList();
    }

    // Google Books

    private async Task<BookFields?> GoogleBooksVolumeAsync(string isbn, CancellationToken ct)
    {
        var items = (await GoogleBooksAsync($"isbn:{isbn}", 5, ct))?.Items ?? [];
        var isbn10 = Isbn.Isbn10FromIsbn13(isbn);
        // Prefer a volume whose identifiers actually include this ISBN.
        var match = items.FirstOrDefault(i => i.VolumeInfo.IndustryIdentifiers?.Any(x => x.Identifier == isbn || x.Identifier == isbn10) == true)
            ?? items.FirstOrDefault();
        return match is null ? null : FromGoogle(match.VolumeInfo);
    }

    private async Task<List<BookFields>?> GoogleBooksSearchAsync(string title, string author, CancellationToken ct)
    {
        var terms = new List<string>();
        if (title.Length > 0) terms.Add($"intitle:{title}");
        if (author.Length > 0) terms.Add($"inauthor:{author}");
        var response = await GoogleBooksAsync(string.Join(' ', terms), 20, ct);
        return response?.Items?.Select(i => FromGoogle(i.VolumeInfo)).ToList();
    }

    private Task<GBResponse?> GoogleBooksAsync(string query, int maxResults, CancellationToken ct)
    {
        var url = $"https://www.googleapis.com/books/v1/volumes?q={Uri.EscapeDataString(query)}&maxResults={maxResults}&printType=books";
        var key = options.Value.GoogleBooksApiKey;
        if (key.Length > 0) url += "&key=" + Uri.EscapeDataString(key);
        return GetAsync<GBResponse>(url, CamelCase, ct);
    }

    private static BookFields FromGoogle(GBResponse.VolumeInfo info)
    {
        var book = new BookFields();
        foreach (var id in info.IndustryIdentifiers ?? [])
        {
            if (id.Type == "ISBN_13") book.Isbn13 = id.Identifier;
            else if (id.Type == "ISBN_10") book.Isbn10 = id.Identifier;
        }
        if (book.Isbn13.Length == 0 && Isbn.Normalize(book.Isbn10) is { } converted) book.Isbn13 = converted;
        book.Title = info.Title ?? "";
        book.Subtitle = info.Subtitle ?? "";
        book.Authors = info.Authors ?? [];
        book.Publisher = info.Publisher ?? "";
        book.PublishedDate = info.PublishedDate ?? "";
        book.PageCount = info.PageCount is > 0 ? info.PageCount : null;
        // Google returns http:// image links; browsers block those on an https page.
        book.CoverUrl = (info.ImageLinks?.Thumbnail ?? info.ImageLinks?.SmallThumbnail)?.Replace("http://", "https://");
        book.Subjects = info.Categories ?? [];
        book.Summary = info.Description ?? "";
        book.Source = "Google Books";
        return book;
    }

    private async Task<T?> GetAsync<T>(string url, JsonSerializerOptions json, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonSerializer.DeserializeAsync<T>(stream, json, ct);
    }

    // Response shapes

    private sealed record Named(string Name);
    private sealed record OLCover(string? Medium, string? Large);
    private sealed record OLIdentifiers([property: JsonPropertyName("isbn_10")] List<string>? Isbn10,
        [property: JsonPropertyName("isbn_13")] List<string>? Isbn13);
    private sealed record OLEdition(string? Title, string? Subtitle, List<Named>? Authors, List<Named>? Publishers,
        string? PublishDate, int? NumberOfPages, List<Named>? Subjects, OLCover? Cover, OLIdentifiers? Identifiers);

    private sealed record OLSearch(List<OLDoc> Docs);
    private sealed record OLDoc(string? Title, string? Subtitle, List<string>? AuthorName, int? FirstPublishYear,
        List<string>? Isbn, List<string>? Publisher, long? CoverI, int? NumberOfPagesMedian, List<string>? Subject);

    private sealed record GBResponse(List<GBResponse.Item>? Items)
    {
        public sealed record Item(VolumeInfo VolumeInfo);
        public sealed record IndustryId(string Type, string Identifier);
        public sealed record ImageLinks(string? SmallThumbnail, string? Thumbnail);
        public sealed record VolumeInfo(string? Title, string? Subtitle, List<string>? Authors, string? Publisher,
            string? PublishedDate, int? PageCount, List<IndustryId>? IndustryIdentifiers, ImageLinks? ImageLinks,
            List<string>? Categories, string? Description);
    }
}

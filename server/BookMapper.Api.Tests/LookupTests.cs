using System.Net;
using System.Net.Http.Json;
using BookMapper.Shared;

namespace BookMapper.Api.Tests;

public sealed class LookupTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Fills_gaps_in_open_library_from_google_books()
    {
        const string isbn = "9780593135204";
        factory.BookSources.Respond($"https://openlibrary.org/api/books?bibkeys=ISBN:{isbn}", """
            { "ISBN:9780593135204": {
                "title": "Project Hail Mary",
                "authors": [ { "name": "Andy Weir" } ],
                "publishers": [ { "name": "Ballantine Books" } ],
                "publish_date": "2021",
                "number_of_pages": 476,
                "subjects": [ { "name": "Science fiction" }, { "name": "nyt:combined-print-fiction=2021-05-23" } ],
                "cover": { "large": "https://covers.openlibrary.org/b/id/1-L.jpg" }
            } }
            """);
        factory.BookSources.Respond($"https://www.googleapis.com/books/v1/volumes?q=isbn%3A{isbn}", """
            { "items": [ { "volumeInfo": {
                "title": "Project Hail Mary",
                "description": "A lone astronaut must save the earth.",
                "categories": [ "Fiction" ],
                "industryIdentifiers": [ { "type": "ISBN_13", "identifier": "9780593135204" } ],
                "imageLinks": { "thumbnail": "http://books.google.com/cover.jpg" }
            } } ] }
            """);

        var client = await factory.SignedInClientAsync();
        var book = await client.GetFromJsonAsync<BookFields>($"/api/lookup/isbn/{isbn}");

        Assert.Equal("Open Library", book!.Source);
        Assert.Equal(476, book.PageCount);
        Assert.Equal("A lone astronaut must save the earth.", book.Summary); // from Google
        Assert.Equal("https://covers.openlibrary.org/b/id/1-L.jpg", book.CoverUrl); // Open Library's cover is kept
        Assert.Equal("0593135202", book.Isbn10); // derived from the ISBN-13
        Assert.Equal(["Science fiction"], book.Subjects); // Open Library's machine tags are dropped
    }

    [Fact]
    public async Task Isbn_10_is_accepted_and_unknown_books_are_404()
    {
        factory.BookSources.Respond("https://openlibrary.org/api/books?bibkeys=ISBN:9780306406157", "{}");
        factory.BookSources.Respond("https://www.googleapis.com/books/v1/volumes?q=isbn%3A9780306406157", """{ "totalItems": 0 }""");

        var client = await factory.SignedInClientAsync();
        var response = await client.GetAsync("/api/lookup/isbn/0-306-40615-2");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_isbn_is_a_bad_request()
    {
        var client = await factory.SignedInClientAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/lookup/isbn/012345678905")).StatusCode);
    }

    [Fact]
    public async Task Both_sources_down_is_reported_as_unavailable()
    {
        var client = await factory.SignedInClientAsync();
        // No stubs for this ISBN, so both requests fail.
        var response = await client.GetAsync("/api/lookup/isbn/9781250313188");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}

public sealed class IsbnTests
{
    [Theory]
    [InlineData("978-0-14-032872-1", "9780140328721")]
    [InlineData("0-306-40615-2", "9780306406157")]
    [InlineData("080442957X", "9780804429573")]
    [InlineData("9798886451740", "9798886451740")]
    public void Normalizes_valid_isbns_to_isbn_13(string raw, string expected) =>
        Assert.Equal(expected, Isbn.Normalize(raw));

    [Theory]
    [InlineData("9780140328722")] // bad checksum
    [InlineData("012345678905")] // a UPC price code
    [InlineData("")]
    public void Rejects_codes_that_are_not_isbns(string raw) => Assert.Null(Isbn.Normalize(raw));

    [Fact]
    public void Converts_back_to_isbn_10_only_for_978() =>
        Assert.Equal(("080442957X", (string?)null),
            (Isbn.Isbn10FromIsbn13("9780804429573"), Isbn.Isbn10FromIsbn13("9798886451740")));
}

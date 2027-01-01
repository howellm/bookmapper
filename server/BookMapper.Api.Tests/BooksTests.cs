using System.Net;
using System.Net.Http.Json;
using BookMapper.Shared;

namespace BookMapper.Api.Tests;

public sealed class BooksTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static BookFields Hobbit(string notes = "") => new()
    {
        Title = "The Hobbit",
        Authors = ["J. R. R. Tolkien"],
        Isbn13 = "9780547928227",
        Notes = notes,
        Source = "Manual",
    };

    [Fact]
    public async Task Books_require_sign_in()
    {
        var response = await factory.CreateClient().GetAsync("/api/books");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Create_update_and_delete_a_book()
    {
        var client = await factory.SignedInClientAsync();
        var id = Guid.NewGuid();

        var created = await client.PutAsJsonAsync($"/api/books/{id}", Hobbit());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var edit = Hobbit(notes: "Signed copy");
        var updated = await client.PutAsJsonAsync($"/api/books/{id}", edit);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        var books = await client.GetFromJsonAsync<List<BookDto>>("/api/books");
        var book = Assert.Single(books!);
        Assert.Equal("Signed copy", book.Notes);
        Assert.Equal(id, book.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/books/{id}")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<List<BookDto>>("/api/books"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/books/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_book_without_a_title_is_rejected()
    {
        var client = await factory.SignedInClientAsync();
        var response = await client.PutAsJsonAsync($"/api/books/{Guid.NewGuid()}", new BookFields { Title = "  " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("title", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task People_cannot_see_or_change_each_others_books()
    {
        var alice = await factory.SignedInClientAsync();
        var bob = await factory.SignedInClientAsync();
        var id = Guid.NewGuid();
        await alice.PutAsJsonAsync($"/api/books/{id}", Hobbit(notes: "Alice's"));

        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/books/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync($"/api/books/{id}")).StatusCode);

        // The same id from Bob makes Bob's own book and leaves Alice's alone.
        Assert.Equal(HttpStatusCode.Created, (await bob.PutAsJsonAsync($"/api/books/{id}", Hobbit(notes: "Bob's"))).StatusCode);
        var alicesBook = await alice.GetFromJsonAsync<BookDto>($"/api/books/{id}");
        Assert.Equal("Alice's", alicesBook!.Notes);
    }
}

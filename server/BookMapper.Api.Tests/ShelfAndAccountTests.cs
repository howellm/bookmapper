using System.Net;
using System.Net.Http.Json;
using BookMapper.Shared;

namespace BookMapper.Api.Tests;

public sealed class ShelfAndAccountTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static string NewHandle() => $"reader-{Guid.NewGuid():N}"[..20];

    private static async Task AddBookAsync(HttpClient client, string title, string notes) =>
        (await client.PutAsJsonAsync($"/api/books/{Guid.NewGuid()}", new BookFields { Title = title, Notes = notes }))
        .EnsureSuccessStatusCode();

    [Fact]
    public async Task A_shelf_is_private_until_shared_and_never_shows_notes()
    {
        var client = await factory.SignedInClientAsync();
        var handle = NewHandle();
        await AddBookAsync(client, "Piranesi", notes: "Lent to Sam");
        var visitor = factory.CreateClient();

        (await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = handle })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/shelves/{handle}")).StatusCode);

        (await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = handle, ShelfPublic = true }))
            .EnsureSuccessStatusCode();
        var response = await visitor.GetAsync($"/api/shelves/{handle.ToUpperInvariant()}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains("Piranesi", json);
        Assert.DoesNotContain("Lent to Sam", json);
    }

    [Fact]
    public async Task Handles_are_validated_and_unique()
    {
        var first = await factory.SignedInClientAsync();
        var second = await factory.SignedInClientAsync();
        var handle = NewHandle();

        (await first.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = handle })).EnsureSuccessStatusCode();
        var taken = await second.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = handle.ToUpperInvariant() });
        Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);
        Assert.Contains("taken", await taken.Content.ReadAsStringAsync());

        foreach (var bad in new[] { "ab", "has space", "-dash-first", "admin" })
        {
            var response = await second.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = bad });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var noHandle = await second.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { ShelfPublic = true });
        Assert.Equal(HttpStatusCode.BadRequest, noHandle.StatusCode);
    }

    [Fact]
    public async Task Profile_reports_the_book_count()
    {
        var client = await factory.SignedInClientAsync("counted@example.com");
        await AddBookAsync(client, "Dune", "");
        await AddBookAsync(client, "Emma", "");

        var profile = await client.GetFromJsonAsync<ProfileDto>("/api/account/profile");
        Assert.Equal("counted@example.com", profile!.Email);
        Assert.Equal(2, profile.BookCount);
    }

    [Fact]
    public async Task Deleting_an_account_removes_its_shelf_and_sign_in()
    {
        var email = $"leaving-{Guid.NewGuid():N}@example.com";
        var client = await factory.SignedInClientAsync(email);
        var handle = NewHandle();
        await AddBookAsync(client, "Middlemarch", "");
        (await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = handle, ShelfPublic = true }))
            .EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/account")).StatusCode);

        var visitor = factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/shelves/{handle}")).StatusCode);
        var login = await visitor.PostAsJsonAsync("/api/auth/login", new { email, password = "correct-horse-9" });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }
}

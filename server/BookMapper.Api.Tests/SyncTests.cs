using System.Net;
using System.Net.Http.Json;
using BookMapper.Shared;

namespace BookMapper.Api.Tests;

public sealed class SyncTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private DateTimeOffset Now => factory.Clock.GetUtcNow();

    private BookDto Book(Guid id, string title, DateTimeOffset editedAt, bool deleted = false) => new()
    {
        Id = id,
        Title = title,
        Authors = ["Ursula K. Le Guin"],
        DateAdded = editedAt,
        UpdatedAt = editedAt,
        IsDeleted = deleted,
    };

    private static async Task<SyncResponse> SyncAsync(HttpClient client, long since, params BookDto[] changes)
    {
        var response = await client.PostAsJsonAsync("/api/sync", new SyncRequest { Since = since, Changes = [.. changes] });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SyncResponse>())!;
    }

    [Fact]
    public async Task Changes_from_one_device_reach_another()
    {
        // Two devices signed in to one account.
        var phone = await factory.SignedInClientAsync("two-devices@example.com");
        var web = factory.CreateClient();
        web.DefaultRequestHeaders.Authorization = phone.DefaultRequestHeaders.Authorization;

        var earthsea = Guid.NewGuid();
        var dispossessed = Guid.NewGuid();
        var phoneFirst = await SyncAsync(phone, 0,
            Book(earthsea, "A Wizard of Earthsea", Now.AddMinutes(-10)),
            Book(dispossessed, "The Dispossessed", Now.AddMinutes(-10)));
        Assert.Equal(2, phoneFirst.Changes.Count);

        var webFirst = await SyncAsync(web, 0);
        Assert.Equal(["A Wizard of Earthsea", "The Dispossessed"], webFirst.Changes.Select(b => b.Title).Order());

        // The web renames one book and deletes the other.
        await SyncAsync(web, webFirst.Cursor,
            Book(earthsea, "A Wizard of Earthsea (50th Anniversary)", Now.AddMinutes(-1)),
            Book(dispossessed, "The Dispossessed", Now.AddMinutes(-1), deleted: true));

        // The phone picks up only what changed since its own last sync, deletion included.
        var phoneSecond = await SyncAsync(phone, phoneFirst.Cursor);
        Assert.Equal(2, phoneSecond.Changes.Count);
        Assert.Equal("A Wizard of Earthsea (50th Anniversary)", phoneSecond.Changes.Single(b => b.Id == earthsea).Title);
        Assert.True(phoneSecond.Changes.Single(b => b.Id == dispossessed).IsDeleted);

        // Nothing new after that.
        Assert.Empty((await SyncAsync(phone, phoneSecond.Cursor)).Changes);
    }

    [Fact]
    public async Task The_newest_edit_wins()
    {
        var client = await factory.SignedInClientAsync();
        var id = Guid.NewGuid();
        var first = await SyncAsync(client, 0, Book(id, "Newer title", Now.AddMinutes(-1)));

        // A device that was offline sends an edit it made earlier. The server keeps the newer one
        // and sends it back, so that device corrects itself.
        var stale = await SyncAsync(client, first.Cursor, Book(id, "Older title", Now.AddMinutes(-30)));
        Assert.Empty(stale.Changes);
        var all = await SyncAsync(client, 0);
        Assert.Equal("Newer title", Assert.Single(all.Changes).Title);
    }

    [Fact]
    public async Task A_device_clock_far_in_the_future_cannot_win_forever()
    {
        var client = await factory.SignedInClientAsync();
        var id = Guid.NewGuid();
        await SyncAsync(client, 0, Book(id, "From a broken clock", Now.AddYears(1)));

        // The server only believes it up to 5 minutes ahead, so 10 minutes later a normal edit wins.
        factory.Clock.Advance(TimeSpan.FromMinutes(10));
        await SyncAsync(client, 0, Book(id, "Fixed", Now));

        Assert.Equal("Fixed", Assert.Single((await SyncAsync(client, 0)).Changes).Title);
    }

    [Fact]
    public async Task A_book_deleted_before_it_synced_is_never_created()
    {
        var client = await factory.SignedInClientAsync();
        var result = await SyncAsync(client, 0, Book(Guid.NewGuid(), "Gone", Now, deleted: true));
        Assert.Empty(result.Changes);
        Assert.Empty((await client.GetFromJsonAsync<List<BookDto>>("/api/books"))!);
    }

    [Fact]
    public async Task Invalid_changes_are_rejected_with_their_position()
    {
        var client = await factory.SignedInClientAsync();
        var response = await client.PostAsJsonAsync("/api/sync", new SyncRequest
        {
            Changes = [Book(Guid.NewGuid(), "Fine", Now), Book(Guid.NewGuid(), "", Now)],
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("changes[1].Title", await response.Content.ReadAsStringAsync());
    }
}

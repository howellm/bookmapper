using System.Net;
using System.Net.Http.Json;
using BookMapper.Api.Admin;
using BookMapper.Api.Data;
using BookMapper.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BookMapper.Api.Tests;

public sealed class LimitsAndPurgeTests
{
    private const long Full = 900L * 1024 * 1024;

    private static BookDto Book(string title, bool deleted = false, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Title = title,
        DateAdded = DateTimeOffset.UtcNow.AddMinutes(-1),
        UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        IsDeleted = deleted,
    };

    [Fact]
    public async Task A_full_database_refuses_new_books_but_still_accepts_deletions()
    {
        using var factory = new ApiFactory();
        var client = await factory.SignedInClientAsync();
        var kept = Book("Kindred");
        (await client.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = [kept] })).EnsureSuccessStatusCode();

        factory.Storage.Bytes = Full;
        using (var scope = factory.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<BookMapper.Api.Storage.StorageGuard>().Invalidate();

        var add = await client.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = [Book("Parable of the Sower")] });
        var put = await client.PutAsJsonAsync($"/api/books/{Guid.NewGuid()}", Book("Dawn"));
        var delete = await client.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = [Book("Kindred", deleted: true, id: kept.Id)] });

        Assert.Equal(HttpStatusCode.InsufficientStorage, add.StatusCode);
        Assert.Equal(HttpStatusCode.InsufficientStorage, put.StatusCode);
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
    }

    [Fact]
    public async Task A_full_database_refuses_new_accounts()
    {
        using var factory = new ApiFactory();
        factory.Storage.Bytes = Full;
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/register")
        {
            Content = JsonContent.Create(new { email = "late@example.com", password = "correct-horse-9" }),
        };
        request.Headers.Add("X-Invite-Code", ApiFactory.InviteCode);

        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        Assert.Contains("StorageFull", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_library_holds_at_most_500_books()
    {
        using var factory = new ApiFactory();
        var client = await factory.SignedInClientAsync();
        for (var i = 0; i < BookRules.MaxBooksPerUser / BookRules.MaxChangesPerSync; i++)
        {
            var batch = Enumerable.Range(0, BookRules.MaxChangesPerSync).Select(n => Book($"Book {i}-{n}")).ToList();
            (await client.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = batch })).EnsureSuccessStatusCode();
        }

        var oneMore = await client.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = [Book("One too many")] });

        Assert.Equal(500, BookRules.MaxBooksPerUser);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, oneMore.StatusCode);
    }

    private static async Task<(int Code, string Output)> RunAsync(ApiFactory factory, params string[] args)
    {
        using var scope = factory.Services.CreateScope();
        var output = new StringWriter();
        var code = await AccountCommands.RunAsync(args, scope.ServiceProvider.GetRequiredService<AppDbContext>(), output);
        return (code, output.ToString());
    }

    [Fact]
    public async Task Purge_deletes_only_unflagged_accounts_and_their_books()
    {
        using var factory = new ApiFactory();
        var demo = await factory.SignedInClientAsync("demo@example.com");
        var friend = await factory.SignedInClientAsync("friend@example.com");
        var stranger = await factory.SignedInClientAsync("bot-1@example.com");
        await factory.SignedInClientAsync("bot-2@example.com");
        foreach (var client in new[] { demo, friend, stranger })
            (await client.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = [Book("Kindred")] })).EnsureSuccessStatusCode();

        Assert.Equal(0, (await RunAsync(factory, "keep", "Demo@Example.com")).Code);
        Assert.Equal(0, (await RunAsync(factory, "keep", "friend@example.com")).Code);

        var preview = await RunAsync(factory, "purge");
        Assert.Contains("bot-1@example.com", preview.Output);
        Assert.Contains("Nothing was deleted", preview.Output);

        var purge = await RunAsync(factory, "purge", "--yes");
        Assert.Equal(0, purge.Code);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(["demo@example.com", "friend@example.com"], await db.Users.OrderBy(u => u.Email).Select(u => u.Email).ToListAsync());
        Assert.Equal(2, await db.Books.CountAsync());
        // The kept account still works.
        Assert.Equal(HttpStatusCode.OK, (await demo.GetAsync("/api/books")).StatusCode);
    }

    [Fact]
    public async Task Purge_refuses_to_run_until_an_account_is_flagged()
    {
        using var factory = new ApiFactory();
        await factory.SignedInClientAsync("demo@example.com");

        var purge = await RunAsync(factory, "purge", "--yes");

        Assert.Equal(1, purge.Code);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.CountAsync());
    }

    [Fact]
    public async Task Unknown_emails_and_commands_are_reported()
    {
        using var factory = new ApiFactory();
        Assert.Equal(1, (await RunAsync(factory, "keep", "nobody@example.com")).Code);
        Assert.Equal(2, (await RunAsync(factory, "wipe")).Code);
    }
}

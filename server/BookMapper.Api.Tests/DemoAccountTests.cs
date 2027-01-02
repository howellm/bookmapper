using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BookMapper.Api.Admin;
using BookMapper.Api.Data;
using BookMapper.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace BookMapper.Api.Tests;

public sealed class DemoAccountTests
{
    private sealed record Tokens(string AccessToken, string RefreshToken, int ExpiresIn);

    private static async Task<HttpClient> DemoClientAsync(ApiFactory factory)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsync("/api/auth/demo", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await response.Content.ReadFromJsonAsync<Tokens>();
        Assert.False(string.IsNullOrEmpty(tokens!.RefreshToken));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    private static BookDto Book(string title) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        DateAdded = DateTimeOffset.UtcNow.AddMinutes(-1),
        UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
    };

    [Fact]
    public async Task Anyone_can_sign_in_to_the_demo_without_a_password_and_everyone_shares_it()
    {
        using var factory = new ApiFactory();
        var first = await DemoClientAsync(factory);
        (await first.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = [Book("Kindred")] })).EnsureSuccessStatusCode();

        var second = await DemoClientAsync(factory);
        var profile = await second.GetFromJsonAsync<ProfileDto>("/api/account/profile");

        Assert.Equal(DemoAccount.Email, profile!.Email);
        Assert.Equal(1, profile.BookCount);
    }

    [Fact]
    public async Task The_demo_account_cannot_sign_in_with_a_password_or_be_registered()
    {
        using var factory = new ApiFactory();
        await DemoClientAsync(factory);
        var client = factory.CreateClient();

        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = DemoAccount.Email, password = "correct-horse-9" });
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/register")
        {
            Content = JsonContent.Create(new { email = DemoAccount.Email, password = "correct-horse-9" }),
        };
        request.Headers.Add("X-Invite-Code", ApiFactory.InviteCode);
        var register = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
    }

    [Fact]
    public async Task The_demo_account_cannot_change_its_settings_or_be_deleted()
    {
        using var factory = new ApiFactory();
        var demo = await DemoClientAsync(factory);

        var delete = await demo.DeleteAsync("/api/account");
        var profile = await demo.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = "mine", ShelfPublic = true });
        var password = await demo.PostAsJsonAsync("/api/auth/manage/info", new { newPassword = "taken-over-1", oldPassword = "" });

        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, profile.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, password.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await demo.GetAsync("/api/account/profile")).StatusCode);
    }

    [Fact]
    public async Task Other_accounts_can_still_change_their_settings()
    {
        using var factory = new ApiFactory();
        var client = await factory.SignedInClientAsync();
        var profile = await client.PutAsJsonAsync("/api/account/profile", new UpdateProfileRequest { Handle = "reader", ShelfPublic = true });
        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
    }

    [Fact]
    public async Task The_demo_library_holds_at_most_250_books()
    {
        using var factory = new ApiFactory();
        var demo = await DemoClientAsync(factory);
        var batch = Enumerable.Range(0, DemoAccount.MaxBooks).Select(n => Book($"Book {n}")).ToList();
        (await demo.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = batch })).EnsureSuccessStatusCode();

        var oneMore = await demo.PostAsJsonAsync("/api/sync", new SyncRequest { Changes = [Book("One too many")] });
        var put = await demo.PutAsJsonAsync($"/api/books/{Guid.NewGuid()}", new BookFields { Title = "Also too many" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, oneMore.StatusCode);
        Assert.Contains("demo library is full", await oneMore.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, put.StatusCode);
    }

    [Fact]
    public async Task Purges_always_keep_the_demo_account()
    {
        using var factory = new ApiFactory();
        await DemoClientAsync(factory);
        await factory.SignedInClientAsync("bot@example.com");

        using var scope = factory.Services.CreateScope();
        var output = new StringWriter();
        var code = await AccountCommands.RunAsync(["purge", "--yes"], scope.ServiceProvider.GetRequiredService<AppDbContext>(), output);

        Assert.Equal(0, code);
        Assert.Equal([DemoAccount.Email], scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.Select(u => u.Email).ToList());
    }
}

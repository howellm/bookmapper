using System.Net;
using System.Net.Http.Json;

namespace BookMapper.Api.Tests;

public sealed class RegistrationTests
{
    private static HttpRequestMessage Register(string? inviteCode, string? email = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/register")
        {
            Content = JsonContent.Create(new { email = email ?? $"new-{Guid.NewGuid():N}@example.com", password = "correct-horse-9" }),
        };
        if (inviteCode is not null) request.Headers.Add("X-Invite-Code", inviteCode);
        return request;
    }

    [Fact]
    public async Task SignUpWithoutTheInviteCodeIsRefused()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var missing = await client.SendAsync(Register(null));
        var wrong = await client.SendAsync(Register("guess"));

        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Contains("InvalidInviteCode", await wrong.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SignUpWithTheInviteCodeWorks()
    {
        using var factory = new ApiFactory();
        var response = await factory.CreateClient().SendAsync(Register(ApiFactory.InviteCode));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SignUpAttemptsAreLimitedPerAddress()
    {
        using var factory = new ApiFactory { AttemptsPerIpPerDay = 3 };
        var client = factory.CreateClient();

        for (var i = 0; i < 3; i++) await client.SendAsync(Register("guess"));
        var fourth = await client.SendAsync(Register(ApiFactory.InviteCode));

        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
    }

    [Fact]
    public async Task SignInIsNotAffectedByTheGate()
    {
        using var factory = new ApiFactory { AttemptsPerIpPerDay = 1 };
        var email = $"reader-{Guid.NewGuid():N}@example.com";
        await factory.SignedInClientAsync(email);

        var login = await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email, password = "correct-horse-9" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task RepeatedWrongPasswordsLockTheAccount()
    {
        using var factory = new ApiFactory();
        var email = $"reader-{Guid.NewGuid():N}@example.com";
        await factory.SignedInClientAsync(email);
        var client = factory.CreateClient();

        for (var i = 0; i < 5; i++)
            await client.PostAsJsonAsync("/api/auth/login", new { email, password = "wrong-password-1" });
        var right = await client.PostAsJsonAsync("/api/auth/login", new { email, password = "correct-horse-9" });

        Assert.Equal(HttpStatusCode.Unauthorized, right.StatusCode);
    }
}

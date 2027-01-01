using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BookMapper.Api.Data;
using BookMapper.Api.Lookup;
using BookMapper.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace BookMapper.Api.Tests;

/// <summary>
/// Runs the real API in memory against a private in-memory SQLite database, with a fake clock
/// and canned responses from the book databases, so tests are fast and repeatable.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
    public StubHandler BookSources { get; } = new();
    public FakeStorageMeter Storage { get; } = new();

    public const string InviteCode = "test-invite";
    /// <summary>Set before the first request; the server reads them when it starts.</summary>
    public int AttemptsPerIpPerDay { get; init; } = 10000;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        _connection.Open();
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:MigrateOnStartup", "false");
        builder.UseSetting("RateLimits:AuthPerMinute", "10000");
        builder.UseSetting("RateLimits:LookupPerMinute", "10000");
        builder.UseSetting("RateLimits:PublicPerMinute", "10000");
        builder.UseSetting("Registration:InviteCode", InviteCode);
        builder.UseSetting("Registration:AttemptsPerIpPerDay", AttemptsPerIpPerDay.ToString());

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseSqlite(_connection));
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IStorageMeter>();
            services.AddSingleton<IStorageMeter>(Storage);
            services.AddHttpClient<BookLookupService>().ConfigurePrimaryHttpMessageHandler(() => BookSources);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
        return host;
    }

    /// <summary>Registers a new account and returns a client that sends its bearer token.</summary>
    public async Task<HttpClient> SignedInClientAsync(string? email = null)
    {
        email ??= $"reader-{Guid.NewGuid():N}@example.com";
        const string password = "correct-horse-9";
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Invite-Code", InviteCode);

        var register = await client.PostAsJsonAsync("/api/auth/register", new { email, password });
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);

        var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = await login.Content.ReadFromJsonAsync<TokenResponse>();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }

    private sealed record TokenResponse(string AccessToken, string RefreshToken);
}

/// <summary>Reports whatever database size a test sets. The guard caches it, so tests that change it use
/// their own factory and set it before the first write.</summary>
public sealed class FakeStorageMeter : IStorageMeter
{
    public long Bytes { get; set; }
    public Task<long> DatabaseBytesAsync(CancellationToken ct) => Task.FromResult(Bytes);
}

/// <summary>Answers outgoing HTTP requests by URL prefix; anything unmatched fails like an outage.</summary>
public sealed class StubHandler : HttpMessageHandler
{
    private readonly List<(string Prefix, HttpStatusCode Status, string Body)> _routes = [];

    public void Respond(string urlPrefix, string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        lock (_routes) _routes.Insert(0, (urlPrefix, status, json));
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (_routes)
        {
            foreach (var (prefix, status, body) in _routes)
            {
                if (url.StartsWith(prefix, StringComparison.Ordinal))
                    return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
            }
        }
        throw new HttpRequestException($"No stub for {url}");
    }
}

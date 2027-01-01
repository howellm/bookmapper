using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace BookMapper.Api.Endpoints;

/// <summary>Per-minute request limits, configurable under "RateLimits" (tests raise them).</summary>
public sealed class RateLimitOptions
{
    public int AuthPerMinute { get; set; } = 20;
    public int LookupPerMinute { get; set; } = 60;
    public int PublicPerMinute { get; set; } = 120;
}

public static class RateLimits
{
    public const string Auth = "auth";
    public const string Lookup = "lookup";
    public const string Public = "public";

    public static IServiceCollection AddBookMapperRateLimits(this IServiceCollection services, IConfiguration config)
    {
        var limits = config.GetSection("RateLimits").Get<RateLimitOptions>() ?? new RateLimitOptions();
        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Sign-in and sign-up are limited per IP address, to slow down password guessing.
            options.AddPolicy(Auth, ctx => PerMinute(ClientIp(ctx), limits.AuthPerMinute));
            // Lookups call free third-party APIs, so each person gets a fair share.
            options.AddPolicy(Lookup, ctx => PerMinute(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? ClientIp(ctx), limits.LookupPerMinute));
            options.AddPolicy(Public, ctx => PerMinute(ClientIp(ctx), limits.PublicPerMinute));
        });
    }

    private static string ClientIp(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static RateLimitPartition<string> PerMinute(string key, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
        });
}

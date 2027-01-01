using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using BookMapper.Api.Storage;

namespace BookMapper.Api.Endpoints;

/// <summary>Who may create an account, configurable under "Registration".</summary>
public sealed class RegistrationOptions
{
    /// <summary>The code new accounts must send in the X-Invite-Code header. Empty closes sign-up entirely.</summary>
    public string InviteCode { get; set; } = "";

    /// <summary>Sign-up attempts allowed per IP address per day.</summary>
    public int AttemptsPerIpPerDay { get; set; } = 10;
}

/// <summary>
/// Guards POST /api/auth/register, which ASP.NET Core Identity maps without any hook of its own. This is a
/// demo service, so sign-up needs an invite code and is limited per IP address.
/// </summary>
public sealed class RegistrationGate
{
    public const string HeaderName = "X-Invite-Code";
    private const string RegisterPath = "/api/auth/register";

    private readonly RequestDelegate _next;
    private readonly RegistrationOptions _options;
    private readonly PartitionedRateLimiter<string> _perIp;

    public RegistrationGate(RequestDelegate next, IConfiguration config)
    {
        _next = next;
        _options = config.GetSection("Registration").Get<RegistrationOptions>() ?? new();
        var permits = Math.Max(1, _options.AttemptsPerIpPerDay);
        _perIp = PartitionedRateLimiter.Create<string, string>(ip =>
            RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = TimeSpan.FromDays(1),
            }));
    }

    public async Task InvokeAsync(HttpContext context, StorageGuard storage)
    {
        if (!HttpMethods.IsPost(context.Request.Method) ||
            !string.Equals(context.Request.Path.Value?.TrimEnd('/'), RegisterPath, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using var lease = _perIp.AttemptAcquire(ip);
        if (!lease.IsAcquired)
        {
            await Reject(context, StatusCodes.Status429TooManyRequests, "TooManySignUps", "Too many sign-up attempts from this network today.");
            return;
        }

        if (string.IsNullOrEmpty(_options.InviteCode))
        {
            await Reject(context, StatusCodes.Status403Forbidden, "SignUpClosed", "Sign-up is closed. This is a demo; use the demo account instead.");
            return;
        }

        var sent = context.Request.Headers[HeaderName].ToString().Trim();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(_options.InviteCode)))
        {
            await Reject(context, StatusCodes.Status403Forbidden, "InvalidInviteCode", "That invite code isn't right. Sign-up needs an invite.");
            return;
        }

        if (await storage.IsFullAsync(context.RequestAborted))
        {
            await Reject(context, StatusCodes.Status507InsufficientStorage, "StorageFull", "The demo server is out of space, so it isn't taking new accounts right now.");
            return;
        }

        await _next(context);
    }

    // Same shape as Identity's validation errors, so both clients show the message the way they show the others.
    private static Task Reject(HttpContext context, int status, string code, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [code] = [message] }, statusCode: status)
            .ExecuteAsync(context);
}

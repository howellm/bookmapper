using BookMapper.Api.Data;
using BookMapper.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;

namespace BookMapper.Api.Endpoints;

/// <summary>
/// One-click sign-in to the shared demo account, so people evaluating BookMapper can try it without an
/// invite code. The account is made on first use, without a password, and is always kept by purges.
/// </summary>
public static class DemoAccountEndpoints
{
    public static void MapDemoAccount(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/auth/demo", SignInAsync).WithTags("Auth").RequireRateLimiting(RateLimits.Auth);

    /// <summary>Answers like /api/auth/login: a JSON body with the access and refresh tokens.</summary>
    private static async Task<Results<EmptyHttpResult, ProblemHttpResult>> SignInAsync(
        UserManager<AppUser> users, SignInManager<AppUser> signIn)
    {
        var demo = await EnsureExistsAsync(users);
        if (demo is null)
            return TypedResults.Problem("The demo account isn't available right now. Try again in a moment.", statusCode: StatusCodes.Status503ServiceUnavailable);

        signIn.AuthenticationScheme = IdentityConstants.BearerScheme;
        await signIn.SignInAsync(demo, isPersistent: false);
        return TypedResults.Empty;
    }

    public static async Task<AppUser?> EnsureExistsAsync(UserManager<AppUser> users)
    {
        if (await users.FindByEmailAsync(DemoAccount.Email) is { } existing) return existing;
        var demo = new AppUser { UserName = DemoAccount.Email, Email = DemoAccount.Email, EmailConfirmed = true, KeepOnPurge = true };
        var result = await users.CreateAsync(demo);
        // Two first visitors at once: the other request made it.
        return result.Succeeded ? demo : await users.FindByEmailAsync(DemoAccount.Email);
    }

    /// <summary>Everyone shares the demo account, so nobody may change its password, email or shelf, or delete it.</summary>
    public static IApplicationBuilder UseDemoAccountGuard(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.User.Identity?.Name is { } name && string.Equals(name, DemoAccount.Email, StringComparison.OrdinalIgnoreCase))
        {
            var path = context.Request.Path;
            var blocked =
                path.StartsWithSegments("/api/auth/manage") ||
                (path.StartsWithSegments("/api/account") && !HttpMethods.IsGet(context.Request.Method));
            if (blocked)
            {
                await Results.Problem(
                    title: "The demo account is shared, so its settings can't be changed. Create your own account to try this.",
                    statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
                return;
            }
        }
        await next(context);
    });
}

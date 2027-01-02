using System.Security.Claims;
using BookMapper.Api.Data;
using BookMapper.Api.Library;
using BookMapper.Api.Lookup;
using BookMapper.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BookMapper.Api.Endpoints;

public static class ApiEndpoints
{
    public static void MapBookMapperApi(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/auth")
            .WithTags("Auth")
            .MapIdentityApi<AppUser>()
            .RequireRateLimiting(RateLimits.Auth);
        app.MapDemoAccount();

        var books = app.MapGroup("/api/books").WithTags("Books").RequireAuthorization();
        books.MapGet("/", ListBooks);
        books.MapGet("/{id:guid}", GetBook);
        books.MapPut("/{id:guid}", PutBook);
        books.MapDelete("/{id:guid}", DeleteBook);

        app.MapPost("/api/sync", Sync).WithTags("Sync").RequireAuthorization();

        var lookup = app.MapGroup("/api/lookup").WithTags("Lookup").RequireAuthorization().RequireRateLimiting(RateLimits.Lookup);
        lookup.MapGet("/isbn/{isbn}", LookupIsbn);
        lookup.MapGet("/search", SearchBooks);

        var account = app.MapGroup("/api/account").WithTags("Account").RequireAuthorization();
        account.MapGet("/profile", GetProfile);
        account.MapPut("/profile", PutProfile);
        account.MapDelete("/", DeleteAccount);

        app.MapGet("/api/shelves/{handle}", GetShelf).WithTags("Public shelves").RequireRateLimiting(RateLimits.Public);

        app.MapGet("/health", () => TypedResults.Ok(new { status = "ok" })).ExcludeFromDescription();
    }

    private static string UserId(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Signed-in user has no id.");

    // Books

    private static async Task<Ok<List<BookDto>>> ListBooks(ClaimsPrincipal user, LibraryService library, CancellationToken ct) =>
        TypedResults.Ok(await library.ListAsync(user.UserId(), ct));

    private static async Task<Results<Ok<BookDto>, NotFound>> GetBook(Guid id, ClaimsPrincipal user, LibraryService library, CancellationToken ct) =>
        await library.GetAsync(user.UserId(), id, ct) is { } book ? TypedResults.Ok(book) : TypedResults.NotFound();

    private static async Task<Results<Created<BookDto>, Ok<BookDto>, ValidationProblem>> PutBook(
        Guid id, BookFields fields, ClaimsPrincipal user, LibraryService library, CancellationToken ct)
    {
        var errors = BookRules.Validate(fields);
        if (errors.Count > 0) return TypedResults.ValidationProblem(errors);
        var (book, created) = await library.UpsertAsync(user.UserId(), id, fields, ct);
        return created ? TypedResults.Created($"/api/books/{id}", book) : TypedResults.Ok(book);
    }

    private static async Task<Results<NoContent, NotFound>> DeleteBook(Guid id, ClaimsPrincipal user, LibraryService library, CancellationToken ct) =>
        await library.DeleteAsync(user.UserId(), id, ct) ? TypedResults.NoContent() : TypedResults.NotFound();

    // Sync

    private static async Task<Results<Ok<SyncResponse>, ValidationProblem>> Sync(
        SyncRequest request, ClaimsPrincipal user, LibraryService library, CancellationToken ct)
    {
        if (request.Changes.Count > BookRules.MaxChangesPerSync)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [nameof(request.Changes)] = [$"Send at most {BookRules.MaxChangesPerSync} changes per sync."],
            });
        for (var i = 0; i < request.Changes.Count; i++)
        {
            var change = request.Changes[i];
            var errors = BookRules.Validate(change, change.IsDeleted);
            if (change.Id == Guid.Empty) errors[nameof(change.Id)] = ["Every book needs an id."];
            if (errors.Count > 0)
                return TypedResults.ValidationProblem(errors.ToDictionary(e => $"changes[{i}].{e.Key}", e => e.Value));
        }
        return TypedResults.Ok(await library.SyncAsync(user.UserId(), request, ct));
    }

    // Lookup

    private static async Task<Results<Ok<BookFields>, NotFound, ValidationProblem>> LookupIsbn(
        string isbn, BookLookupService lookup, CancellationToken ct)
    {
        if (Isbn.Normalize(isbn) is not { } isbn13)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["isbn"] = ["That isn't a valid ISBN."] });
        return await lookup.LookupAsync(isbn13, ct) is { } book ? TypedResults.Ok(book) : TypedResults.NotFound();
    }

    private static async Task<Ok<List<BookFields>>> SearchBooks(
        BookLookupService lookup, CancellationToken ct, string title = "", string author = "") =>
        TypedResults.Ok(await lookup.SearchAsync(title, author, ct));

    // Account

    private static async Task<Ok<ProfileDto>> GetProfile(ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        var id = user.UserId();
        var profile = await db.Users.Where(u => u.Id == id)
            .Select(u => new ProfileDto
            {
                Email = u.Email ?? "",
                Handle = u.Handle,
                ShelfPublic = u.ShelfPublic,
                BookCount = db.Books.Count(b => b.UserId == id && b.DeletedAt == null),
            })
            .SingleAsync(ct);
        return TypedResults.Ok(profile);
    }

    private static async Task<Results<Ok<ProfileDto>, ValidationProblem>> PutProfile(
        UpdateProfileRequest request, ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        var handle = string.IsNullOrWhiteSpace(request.Handle) ? null : HandleRules.Normalize(request.Handle);
        ValidationProblem Invalid(string message) =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.Handle)] = [message] });

        if (handle is not null && !HandleRules.IsValid(handle)) return Invalid($"A handle is {HandleRules.Description}");
        if (request.ShelfPublic && handle is null) return Invalid("Pick a handle to share your shelf.");

        var id = user.UserId();
        var account = await db.Users.SingleAsync(u => u.Id == id, ct);
        if (handle is not null && handle != account.Handle && await db.Users.AnyAsync(u => u.Handle == handle, ct))
            return Invalid("That handle is taken.");

        account.Handle = handle;
        account.ShelfPublic = request.ShelfPublic;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Invalid("That handle is taken."); // someone claimed it between the check and the save
        }
        return await GetProfile(user, db, ct);
    }

    /// <summary>Deletes the account and every book in it. Apple requires in-app account deletion for apps with sign-up.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAccount(ClaimsPrincipal user, UserManager<AppUser> users)
    {
        var account = await users.FindByIdAsync(user.UserId());
        if (account is null) return TypedResults.NoContent();
        var result = await users.DeleteAsync(account);
        return result.Succeeded
            ? TypedResults.NoContent()
            : TypedResults.Problem("The account couldn't be deleted. Try again.", statusCode: StatusCodes.Status500InternalServerError);
    }

    // Public shelves

    /// <summary>A private shelf and a missing one both return 404, so handles can't be probed.</summary>
    private static async Task<Results<Ok<ShelfDto>, NotFound>> GetShelf(string handle, AppDbContext db, CancellationToken ct)
    {
        handle = HandleRules.Normalize(handle);
        var owner = await db.Users.AsNoTracking()
            .Where(u => u.Handle == handle && u.ShelfPublic)
            .Select(u => new { u.Id, u.Handle })
            .SingleOrDefaultAsync(ct);
        if (owner is null) return TypedResults.NotFound();

        var books = await db.Books.AsNoTracking()
            .Where(b => b.UserId == owner.Id && b.DeletedAt == null)
            .OrderBy(b => b.Title)
            .ToListAsync(ct);
        return TypedResults.Ok(new ShelfDto { Handle = owner.Handle!, Books = books.ConvertAll(b => b.ToShelfDto()) });
    }
}

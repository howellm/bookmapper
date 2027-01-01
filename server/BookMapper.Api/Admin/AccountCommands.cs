using BookMapper.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace BookMapper.Api.Admin;

/// <summary>
/// Account housekeeping, run from a terminal against whichever database ConnectionStrings:Default points at:
/// <code>dotnet run --project BookMapper.Api -- accounts list</code>
/// Free hosting has no shell, so run these on your own computer with the live connection string set.
/// </summary>
public static class AccountCommands
{
    public const string Name = "accounts";

    public const string Usage = """
        Usage: dotnet run --project BookMapper.Api -- accounts <command>

          list                 Show every account, its book count and whether it's kept
          keep <email>         Flag an account to survive purges (do this for the demo account first)
          unkeep <email>       Remove that flag
          purge                Show which accounts a purge would delete, without deleting anything
          purge --yes          Delete every account that isn't kept, with its books
        """;

    public static async Task<int> RunAsync(string[] args, AppDbContext db, TextWriter output, CancellationToken ct = default)
    {
        switch (args)
        {
            case ["list"]:
                await ListAsync(db, output, ct);
                return 0;
            case ["keep", var email]:
                return await SetKeepAsync(db, output, email, keep: true, ct);
            case ["unkeep", var email]:
                return await SetKeepAsync(db, output, email, keep: false, ct);
            case ["purge"]:
                return await PurgeAsync(db, output, confirmed: false, ct);
            case ["purge", "--yes"]:
                return await PurgeAsync(db, output, confirmed: true, ct);
            default:
                output.WriteLine(Usage);
                return 2;
        }
    }

    private static async Task ListAsync(AppDbContext db, TextWriter output, CancellationToken ct)
    {
        var rows = await Summaries(db).ToListAsync(ct);
        foreach (var row in rows)
            output.WriteLine($"{(row.Keep ? "KEEP" : "    ")}  {row.Email,-40} {row.Books,5} books  since {row.CreatedAt:yyyy-MM-dd}");
        output.WriteLine($"{rows.Count} accounts, {rows.Count(r => r.Keep)} kept.");
    }

    private static async Task<int> SetKeepAsync(AppDbContext db, TextWriter output, string email, bool keep, CancellationToken ct)
    {
        var normalized = email.Trim().ToUpperInvariant();
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, ct);
        if (user is null)
        {
            output.WriteLine($"No account uses {email}.");
            return 1;
        }
        user.KeepOnPurge = keep;
        await db.SaveChangesAsync(ct);
        output.WriteLine(keep ? $"{user.Email} will be kept by purges." : $"{user.Email} is no longer kept; the next purge deletes it.");
        return 0;
    }

    private static async Task<int> PurgeAsync(AppDbContext db, TextWriter output, bool confirmed, CancellationToken ct)
    {
        var rows = await Summaries(db).ToListAsync(ct);
        var doomed = rows.Where(r => !r.Keep).ToList();

        // Without this, a purge before flagging the demo account would delete it.
        if (rows.Count > 0 && rows.All(r => !r.Keep))
        {
            output.WriteLine("No account is flagged to keep, so a purge would delete every account, the demo one included.");
            output.WriteLine("Flag the ones to keep first: accounts keep <email>");
            return 1;
        }
        if (doomed.Count == 0)
        {
            output.WriteLine("Nothing to purge: every account is kept.");
            return 0;
        }

        output.WriteLine($"{(confirmed ? "Deleting" : "A purge would delete")} {doomed.Count} accounts and {doomed.Sum(d => d.Books)} books:");
        foreach (var row in doomed) output.WriteLine($"  {row.Email}");
        output.WriteLine($"Keeping: {string.Join(", ", rows.Where(r => r.Keep).Select(r => r.Email))}");
        if (!confirmed)
        {
            output.WriteLine("Nothing was deleted. Run 'accounts purge --yes' to delete them.");
            return 0;
        }

        // Books, sign-in tokens and the rest of Identity's per-user rows cascade with the account.
        var deleted = await db.Users.Where(u => !u.KeepOnPurge).ExecuteDeleteAsync(ct);
        output.WriteLine($"Deleted {deleted} accounts.");

        if (db.Database.IsNpgsql())
        {
            // Deleted rows keep their disk space until the tables are rewritten, and the storage guard
            // (and Neon's limit) go by disk space.
            await db.Database.ExecuteSqlRawAsync("""VACUUM FULL "Books", "AspNetUsers", "AspNetUserClaims", "AspNetUserLogins", "AspNetUserTokens", "AspNetUserRoles" """, ct);
            var size = await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct);
            output.WriteLine($"Database is now {size / 1024.0 / 1024.0:N1} MB. The server notices within 2 minutes.");
        }
        return 0;
    }

    private sealed record Summary(string Email, bool Keep, int Books, DateTime CreatedAt);

    private static IQueryable<Summary> Summaries(AppDbContext db) =>
        db.Users
            .OrderByDescending(u => u.KeepOnPurge).ThenBy(u => u.CreatedAt)
            .Select(u => new Summary(u.Email ?? "", u.KeepOnPurge, db.Books.Count(b => b.UserId == u.Id && b.DeletedAt == null), u.CreatedAt));
}

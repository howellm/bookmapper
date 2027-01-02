using BookMapper.Api.Data;
using BookMapper.Api.Storage;
using BookMapper.Shared;
using Microsoft.EntityFrameworkCore;

namespace BookMapper.Api.Library;

public sealed class LibraryLimitException(int limit, bool demo)
    : Exception(demo
        ? $"The shared demo library is full ({limit:N0} books). Delete some, or create your own account for up to {BookRules.MaxBooksPerUser:N0}."
        : $"A library can hold up to {limit:N0} books.");

/// <summary>
/// Every write to a person's books goes through here, so each one gets a fresh sync version and
/// concurrent writes for the same person are retried instead of clashing.
/// </summary>
public sealed class LibraryService(AppDbContext db, TimeProvider clock, StorageGuard storage)
{
    /// <summary>How far ahead of the server's clock an edit may claim to be. Stops a device with a wrong
    /// clock from making its edits win forever.</summary>
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    public async Task<List<BookDto>> ListAsync(string userId, CancellationToken ct)
    {
        var books = await db.Books.AsNoTracking()
            .Where(b => b.UserId == userId && b.DeletedAt == null)
            .OrderByDescending(b => b.DateAdded)
            .ToListAsync(ct);
        return books.ConvertAll(b => b.ToDto());
    }

    public async Task<BookDto?> GetAsync(string userId, Guid id, CancellationToken ct)
    {
        var book = await db.Books.AsNoTracking()
            .SingleOrDefaultAsync(b => b.UserId == userId && b.Id == id && b.DeletedAt == null, ct);
        return book?.ToDto();
    }

    /// <summary>Creates or replaces a book, stamped with the server's time (used by the web app).</summary>
    public async Task<(BookDto Book, bool Created)> UpsertAsync(string userId, Guid id, BookFields fields, CancellationToken ct)
    {
        await storage.EnsureRoomAsync(ct);
        return await WithRetryAsync(async () =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
            var book = await db.Books.SingleOrDefaultAsync(b => b.UserId == userId && b.Id == id, ct);
            var now = clock.GetUtcNow().UtcDateTime;
            var created = book is null || book.DeletedAt is not null;
            if (book is null)
            {
                await EnsureRoomAsync(user, 1, ct);
                book = new Book { Id = id, UserId = userId, DateAdded = now };
                db.Books.Add(book);
            }
            book.Apply(fields);
            book.UpdatedAt = now;
            book.DeletedAt = null;
            book.Version = ++user.SyncVersion;
            await db.SaveChangesAsync(ct);
            return (book.ToDto(), created);
        });
    }

    /// <summary>Marks a book deleted. Returns false when there was no such book.</summary>
    public Task<bool> DeleteAsync(string userId, Guid id, CancellationToken ct) =>
        WithRetryAsync(async () =>
        {
            var book = await db.Books.SingleOrDefaultAsync(b => b.UserId == userId && b.Id == id && b.DeletedAt == null, ct);
            if (book is null) return false;
            var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
            var now = clock.GetUtcNow().UtcDateTime;
            book.DeletedAt = now;
            book.UpdatedAt = now;
            book.Version = ++user.SyncVersion;
            await db.SaveChangesAsync(ct);
            return true;
        });

    /// <summary>
    /// Applies a device's changes (the newest edit of each book wins) and returns everything that changed
    /// since the device's cursor, including books it just sent, so it can adopt the winning copy.
    /// </summary>
    public async Task<SyncResponse> SyncAsync(string userId, SyncRequest request, CancellationToken ct)
    {
        // Deletions free space, so they're always accepted.
        if (request.Changes.Any(c => !c.IsDeleted)) await storage.EnsureRoomAsync(ct);
        return await WithRetryAsync(async () =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
            var now = clock.GetUtcNow().UtcDateTime;

            if (request.Changes.Count > 0)
            {
                var ids = request.Changes.Select(c => c.Id).Distinct().ToList();
                var existing = await db.Books
                    .Where(b => b.UserId == userId && ids.Contains(b.Id))
                    .ToDictionaryAsync(b => b.Id, ct);

                var newBooks = ids.Count(id => !existing.ContainsKey(id));
                if (newBooks > 0) await EnsureRoomAsync(user, newBooks, ct);

                foreach (var change in request.Changes)
                {
                    var editedAt = Min(change.UpdatedAt.UtcDateTime, now + MaxClockSkew);
                    if (existing.TryGetValue(change.Id, out var book))
                    {
                        if (editedAt <= book.UpdatedAt) continue; // the server's copy is newer
                    }
                    else
                    {
                        if (change.IsDeleted) continue; // deleted before it ever reached the server
                        book = new Book { Id = change.Id, UserId = userId, DateAdded = Min(change.DateAdded.UtcDateTime, now) };
                        db.Books.Add(book);
                        existing[change.Id] = book;
                    }

                    book.Apply(change);
                    book.UpdatedAt = editedAt;
                    book.DeletedAt = change.IsDeleted ? (book.DeletedAt ?? now) : null;
                    book.Version = ++user.SyncVersion;
                }
                await db.SaveChangesAsync(ct);
            }

            var query = db.Books.AsNoTracking().Where(b => b.UserId == userId && b.Version > request.Since);
            // A first sync has nothing to delete, so tombstones would be wasted bytes.
            if (request.Since == 0) query = query.Where(b => b.DeletedAt == null);
            var changed = await query.OrderBy(b => b.Version).ToListAsync(ct);

            return new SyncResponse { Cursor = user.SyncVersion, Changes = changed.ConvertAll(b => b.ToDto()) };
        });
    }

    private async Task EnsureRoomAsync(AppUser user, int adding, CancellationToken ct)
    {
        var demo = string.Equals(user.Email, DemoAccount.Email, StringComparison.OrdinalIgnoreCase);
        var limit = demo ? DemoAccount.MaxBooks : BookRules.MaxBooksPerUser;
        var count = await db.Books.CountAsync(b => b.UserId == user.Id && b.DeletedAt == null, ct);
        if (count + adding > limit) throw new LibraryLimitException(limit, demo);
    }

    /// <summary>Retries when another request for the same person bumped their sync version first
    /// (a concurrency conflict) or inserted the same new book first (a key conflict).</summary>
    private async Task<T> WithRetryAsync<T>(Func<Task<T>> operation)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (DbUpdateException) when (attempt < 4)
            {
                db.ChangeTracker.Clear();
                await Task.Delay(Random.Shared.Next(10, 50) * attempt);
            }
        }
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}

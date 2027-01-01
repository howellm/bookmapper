using BookMapper.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BookMapper.Api.Storage;

/// <summary>Configurable under "Storage".</summary>
public sealed class StorageOptions
{
    /// <summary>New and edited books, and new accounts, are refused once the database is this big. Neon's free
    /// plan stops all writes at 1 GB, so this keeps headroom for sign-ins, deletions and the demo account.</summary>
    public int MaxDatabaseMegabytes { get; set; } = 800;
}

public sealed class StorageFullException() : Exception("The demo server is out of space, so new books can't be saved right now. Deleting books still works.");

/// <summary>Reports how big the database is, in bytes.</summary>
public interface IStorageMeter
{
    Task<long> DatabaseBytesAsync(CancellationToken ct);
}

/// <summary>Asks PostgreSQL. Other databases (the tests use SQLite) report 0.</summary>
public sealed class PostgresStorageMeter(AppDbContext db) : IStorageMeter
{
    public async Task<long> DatabaseBytesAsync(CancellationToken ct) =>
        db.Database.IsNpgsql()
            ? await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct)
            : 0;
}

/// <summary>
/// Stops a flood of accounts or books from filling the free database, which would block writes for everyone.
/// The size is cached for a couple of minutes, so the check costs nothing on most requests.
/// </summary>
public sealed class StorageGuard(IStorageMeter meter, IMemoryCache cache, IConfiguration config)
{
    private static readonly object CacheKey = new();
    private readonly long _limitBytes = (config.GetSection("Storage").Get<StorageOptions>() ?? new()).MaxDatabaseMegabytes * 1024L * 1024L;

    public async Task<bool> IsFullAsync(CancellationToken ct)
    {
        var bytes = await cache.GetOrCreateAsync(CacheKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            return meter.DatabaseBytesAsync(ct);
        });
        return bytes >= _limitBytes;
    }

    public async Task EnsureRoomAsync(CancellationToken ct)
    {
        if (await IsFullAsync(ct)) throw new StorageFullException();
    }

    /// <summary>Forget the cached size, after a purge frees space.</summary>
    public void Invalidate() => cache.Remove(CacheKey);
}

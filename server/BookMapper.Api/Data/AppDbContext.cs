using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BookMapper.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser>(options), IDataProtectionKeyContext
{
    public DbSet<Book> Books => Set<Book>();

    /// <summary>Sign-in tokens are encrypted with these keys. Keeping them in the database means tokens survive
    /// restarts and redeploys, which matter on free hosting that sleeps and restarts often.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(user =>
        {
            user.Property(u => u.Handle).HasMaxLength(30);
            user.HasIndex(u => u.Handle).IsUnique();
            user.Property(u => u.SyncVersion).IsConcurrencyToken();
        });

        builder.Entity<Book>(book =>
        {
            book.HasKey(b => new { b.UserId, b.Id });
            book.HasOne(b => b.User).WithMany().HasForeignKey(b => b.UserId).OnDelete(DeleteBehavior.Cascade);
            book.HasIndex(b => new { b.UserId, b.Version });
            book.Property(b => b.Title).HasMaxLength(500);
            book.Property(b => b.Subtitle).HasMaxLength(500);
            book.Property(b => b.Isbn13).HasMaxLength(20);
            book.Property(b => b.Isbn10).HasMaxLength(20);
            book.Property(b => b.Publisher).HasMaxLength(200);
            book.Property(b => b.PublishedDate).HasMaxLength(50);
            book.Property(b => b.CoverUrl).HasMaxLength(1000);
            book.Property(b => b.Summary).HasMaxLength(10_000);
            book.Property(b => b.Notes).HasMaxLength(5_000);
            book.Property(b => b.Source).HasMaxLength(50);
        });
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every DateTime is UTC. Without this, providers that don't store the kind (SQLite in tests)
        // hand back "Unspecified" dates that would be misread as local time.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcConverter>();
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}

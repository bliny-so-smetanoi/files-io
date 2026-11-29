using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FilesIo.Infrastructure.Persistence;

public static class DatabaseSetup
{
    public const string ConnectionStringName = "FilesIo";

    internal static void AddFilesIoDatabase(this IServiceCollection services) =>
        services.AddPooledDbContextFactory<FilesIoDbContext>((sp, o) =>
        {
            // Resolved lazily so environment and test configuration overrides apply.
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} is required (e.g. 'Data Source=/data/filesio.db').");
            }

            o.UseSqlite(connectionString);
        });

    /// <summary>Creates the database directory, applies migrations and enables WAL. Run once at startup (single instance).</summary>
    public static async Task MigrateFilesIoDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var factory = services.GetRequiredService<IDbContextFactory<FilesIoDbContext>>();
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var dataSource = new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
        var directory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
        if (!string.IsNullOrEmpty(directory) && dataSource != ":memory:")
        {
            Directory.CreateDirectory(directory);
        }

        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
    }
}

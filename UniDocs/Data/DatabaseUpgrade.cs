using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace UniDocs.Data;

internal static class DatabaseUpgrade
{
    // Databases created by EnsureCreated already contain everything up to this migration.
    private const string LastEnsureCreatedMigration = "20260721155044_AddVipSubscription";

    public static async Task RunAsync(AppDbContext db, CancellationToken token = default)
    {
        var database = db.GetService<IRelationalDatabaseCreator>();
        if (!await database.ExistsAsync(token)) await database.CreateAsync(token);

        // One session lock covers the whole upgrade, so instances that start together do not collide.
        await db.Database.OpenConnectionAsync(token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock @Resource = N'UniDocs.DatabaseUpgrade',
                    @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 60000;
                IF @result < 0 THROW 50000, 'Could not acquire the database upgrade lock.', 1;
                """, token);
            await RecordExistingSchemaAsync(db, token);
            await db.Database.MigrateAsync(token);
            await FillSearchTextAsync(db, token);
        }
        finally
        {
            // Closing the session releases the lock, also when the upgrade failed.
            await db.Database.CloseConnectionAsync();
        }
    }

    // Rows written before the search column existed, or by a SQL script, have no search text yet.
    private static async Task FillSearchTextAsync(AppDbContext db, CancellationToken token)
    {
        while (true)
        {
            var documents = await db.Documents.Where(d => d.SearchText == "").OrderBy(d => d.Id).Take(500).ToListAsync(token);
            var courses = await db.Courses.Where(c => c.SearchText == "").OrderBy(c => c.Id).Take(500).ToListAsync(token);
            if (documents.Count + courses.Count == 0) return;
            documents.ForEach(document => document.RefreshSearchText());
            courses.ForEach(course => course.RefreshSearchText());
            await db.SaveChangesAsync(token);
            db.ChangeTracker.Clear();
        }
    }

    private static async Task RecordExistingSchemaAsync(AppDbContext db, CancellationToken token)
    {
        var history = db.GetService<IHistoryRepository>();
        if (await history.ExistsAsync(token) || !await UsersHasColumnAsync("Id")) return;
        if (!await UsersHasColumnAsync("VipExpirationDate"))
            throw new InvalidOperationException(
                "This database is older than the supported upgrade path. Restore a newer backup or update its schema first.");

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync(history.GetCreateScript(), token);
        foreach (var id in db.Database.GetMigrations()
                     .Where(id => string.CompareOrdinal(id, LastEnsureCreatedMigration) <= 0))
            await db.Database.ExecuteSqlRawAsync(
                history.GetInsertScript(new HistoryRow(id, ProductInfo.GetVersion())), token);
        await transaction.CommitAsync(token);

        async Task<bool> UsersHasColumnAsync(string column) =>
            await db.Database.SqlQuery<int>(
                $"SELECT CASE WHEN COL_LENGTH(N'dbo.Users', {column}) IS NULL THEN 0 ELSE 1 END AS [Value]")
                .SingleAsync(token) == 1;
    }
}

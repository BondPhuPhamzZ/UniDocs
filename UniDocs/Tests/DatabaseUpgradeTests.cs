using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using UniDocs.Data;

namespace UniDocs.Tests;

public sealed class DatabaseUpgradeTests : IDisposable
{
    private readonly string connection = TestDatabase.NewConnectionString();

    [SqlFact]
    public async Task InstancesThatStartTogetherUpgradeOnce()
    {
        await CreatePreviousRelease();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            using var db = TestDatabase.Open(connection);
            await DatabaseUpgrade.RunAsync(db);
        }));
        using var check = TestDatabase.Open(connection);
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());
    }

    [SqlFact]
    public async Task DatabaseFromThePreviousReleaseKeepsItsData()
    {
        await CreatePreviousRelease();
        using (var db = TestDatabase.Open(connection))
        {
            await DatabaseUpgrade.RunAsync(db);
            await DatabaseUpgrade.RunAsync(db);
        }

        using var check = TestDatabase.Open(connection);
        Assert.Empty(await check.Database.GetPendingMigrationsAsync());
        Assert.Equal("a@example.test", (await check.Users.SingleAsync()).Email);
        var document = await check.Documents.SingleAsync();
        Assert.Null(document.ContentHash);
        Assert.Equal("de cuong\n", document.SearchText);
        Assert.Equal("it04\nweb", (await check.Courses.SingleAsync()).SearchText);
        Assert.Single(await check.SavedDocuments.ToListAsync());
        var order = await check.VnPayOrders.SingleAsync();
        Assert.Equal(4_900_000L, order.AmountInMinorUnits);
        Assert.Equal("123", order.GatewayTransactionNo);
        Assert.Null(order.CreatedAtUtc);
    }

    [SqlFact]
    public async Task DuplicateAccountsStopTheUpgradeWithoutChangingData()
    {
        await CreatePreviousRelease();
        using var db = TestDatabase.Open(connection);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT dbo.Users (FirstName, LastName, Email, PasswordHash, Role, IsActive, Credits, DailyDownloadCount)
            VALUES ('B', 'B', 'A@example.test', 'x', 0, 1, 3, 0);
            """);
        var error = await Assert.ThrowsAsync<SqlException>(() => DatabaseUpgrade.RunAsync(db));
        Assert.Contains("share one email", error.Message);
        Assert.Equal(2, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.SavedDocuments").SingleAsync());

        await db.Database.ExecuteSqlRawAsync("DELETE dbo.Users WHERE FirstName = 'B'");
        await DatabaseUpgrade.RunAsync(db);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    // The previous release used EnsureCreated, so its tables exist without a migration history.
    private async Task CreatePreviousRelease()
    {
        using var db = TestDatabase.Open(connection);
        await db.GetService<IMigrator>().MigrateAsync("20260721155044_AddVipSubscription");
        await db.Database.ExecuteSqlRawAsync("""
            DROP TABLE [__EFMigrationsHistory];
            CREATE TABLE dbo.VnPayOrders (
                Reference varchar(32) NOT NULL PRIMARY KEY,
                UserId int NOT NULL REFERENCES dbo.Users(Id),
                MerchantCode varchar(8) NOT NULL,
                AmountInMinorUnits bigint NOT NULL,
                VipMonths int NOT NULL,
                CompletedAtUtc datetime2 NULL,
                Succeeded bit NOT NULL,
                GatewayTransactionNo varchar(15) NULL
            );
            CREATE UNIQUE INDEX IX_VnPayOrders_Merchant_Transaction
                ON dbo.VnPayOrders(MerchantCode, GatewayTransactionNo) WHERE GatewayTransactionNo IS NOT NULL;
            INSERT dbo.Users (FirstName, LastName, Email, PasswordHash, Role, IsActive, Credits, DailyDownloadCount)
            VALUES ('A', 'A', 'a@example.test', 'x', 0, 1, 3, 0);
            INSERT dbo.Courses (CourseCode, CourseName) VALUES ('IT04', 'Web');
            INSERT dbo.Documents (Title, Description, DocType, AcademicYear, FilePath, UploadDate, DownloadCount, Status, UserId, CourseId)
            VALUES (N'Đề cương', '', '', '', '/uploads/old.pdf', SYSDATETIME(), 0, 1, 1, 1);
            INSERT dbo.SavedDocuments (UserId, DocumentId, SavedDate) VALUES (1, 1, SYSDATETIME()), (1, 1, SYSDATETIME());
            INSERT dbo.VnPayOrders VALUES ('ref', 1, 'TESTCODE', 4900000, 1, SYSUTCDATETIME(), 1, '123');
            """);
    }

    public void Dispose()
    {
        if (TestDatabase.Server is null) return;
        using var db = TestDatabase.Open(connection);
        db.Database.EnsureDeleted();
    }
}

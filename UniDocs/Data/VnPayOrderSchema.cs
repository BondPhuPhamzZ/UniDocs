using Microsoft.EntityFrameworkCore;

namespace UniDocs.Data;

internal static class VnPayOrderSchema
{
    public static Task EnsureCreatedAsync(AppDbContext db) =>
        // Existing UniDocs databases were created with EnsureCreated, without a migrations history.
        db.Database.ExecuteSqlRawAsync("""
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock
                @Resource = N'UniDocs.VnPayOrders.Schema', @LockMode = N'Exclusive',
                @LockOwner = N'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0
                THROW 50000, 'Could not acquire the VNPay schema lock.', 1;

            IF OBJECT_ID(N'dbo.VnPayOrders', N'U') IS NULL
            BEGIN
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
                    ON dbo.VnPayOrders(MerchantCode, GatewayTransactionNo)
                    WHERE GatewayTransactionNo IS NOT NULL;
            END;
            COMMIT TRANSACTION;
            """);
}

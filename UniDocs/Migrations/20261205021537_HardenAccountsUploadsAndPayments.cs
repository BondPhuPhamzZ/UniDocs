using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniDocs.Migrations
{
    /// <inheritdoc />
    public partial class HardenAccountsUploadsAndPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Accounts and courses are never merged automatically. Stop with a clear message instead.
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM dbo.Users GROUP BY Email HAVING COUNT(*) > 1)
                    THROW 50001, 'Upgrade stopped: several accounts share one email address. Resolve them in dbo.Users and start again.', 1;
                IF EXISTS (SELECT 1 FROM dbo.Users WHERE LEN(Email) > 256)
                    THROW 50002, 'Upgrade stopped: an account email is longer than 256 characters. Correct it in dbo.Users and start again.', 1;
                IF EXISTS (SELECT 1 FROM dbo.Courses GROUP BY CourseCode HAVING COUNT(*) > 1)
                    THROW 50003, 'Upgrade stopped: several courses share one course code. Resolve them in dbo.Courses and start again.', 1;
                """);

            // A favorite carries no data of its own, so keep only the first of any duplicates.
            migrationBuilder.Sql("""
                DELETE saved FROM dbo.SavedDocuments AS saved
                WHERE EXISTS (SELECT 1 FROM dbo.SavedDocuments AS earlier
                    WHERE earlier.UserId = saved.UserId AND earlier.DocumentId = saved.DocumentId AND earlier.Id < saved.Id);
                """);

            migrationBuilder.DropIndex(
                name: "IX_SavedDocuments_UserId",
                table: "SavedDocuments");

            migrationBuilder.AlterColumn<string>(
                name: "Email",
                table: "Users",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AddColumn<string>(
                name: "ContentHash",
                table: "Documents",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RemovedByAdmin",
                table: "Documents",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Earlier versions created this table outside the migrations, so it may already hold orders.
            migrationBuilder.Sql("""
                IF OBJECT_ID(N'dbo.VnPayOrders', N'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.VnPayOrders (
                        Reference varchar(32) NOT NULL CONSTRAINT PK_VnPayOrders PRIMARY KEY,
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
                """);

            migrationBuilder.AddColumn<DateTime>(
                name: "CreatedAtUtc",
                schema: "dbo",
                table: "VnPayOrders",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SavedDocuments_UserId_DocumentId",
                table: "SavedDocuments",
                columns: new[] { "UserId", "DocumentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Documents_ContentHash",
                table: "Documents",
                column: "ContentHash",
                filter: "[ContentHash] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_Documents_ContentHash_Listed",
                table: "Documents",
                column: "ContentHash",
                unique: true,
                filter: "[ContentHash] IS NOT NULL AND [Status] <> 2");

            migrationBuilder.CreateIndex(
                name: "IX_Courses_CourseCode",
                table: "Courses",
                column: "CourseCode",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The order table predates this migration and holds payment records. Keep it.
            migrationBuilder.DropColumn(
                name: "CreatedAtUtc",
                schema: "dbo",
                table: "VnPayOrders");

            migrationBuilder.DropIndex(
                name: "IX_Users_Email",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_SavedDocuments_UserId_DocumentId",
                table: "SavedDocuments");

            migrationBuilder.DropIndex(
                name: "IX_Documents_ContentHash",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "UX_Documents_ContentHash_Listed",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_Courses_CourseCode",
                table: "Courses");

            migrationBuilder.DropColumn(
                name: "ContentHash",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "RemovedByAdmin",
                table: "Documents");

            migrationBuilder.AlterColumn<string>(
                name: "Email",
                table: "Users",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(256)",
                oldMaxLength: 256);

            migrationBuilder.CreateIndex(
                name: "IX_SavedDocuments_UserId",
                table: "SavedDocuments",
                column: "UserId");
        }
    }
}

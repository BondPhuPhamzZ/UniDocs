using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UniDocs.Migrations
{
    /// <inheritdoc />
    public partial class AddLibrarySearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Documents_CourseId",
                table: "Documents");

            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "Documents",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "",
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "Courses",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: false,
                defaultValue: "",
                collation: "Latin1_General_100_BIN2");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_CourseId_Status_UploadDate_Id",
                table: "Documents",
                columns: new[] { "CourseId", "Status", "UploadDate", "Id" },
                descending: new[] { false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "IX_Documents_Status_UploadDate_Id",
                table: "Documents",
                columns: new[] { "Status", "UploadDate", "Id" },
                descending: new[] { false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Documents_CourseId_Status_UploadDate_Id",
                table: "Documents");

            migrationBuilder.DropIndex(
                name: "IX_Documents_Status_UploadDate_Id",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "Documents");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "Courses");

            migrationBuilder.CreateIndex(
                name: "IX_Documents_CourseId",
                table: "Documents",
                column: "CourseId");
        }
    }
}

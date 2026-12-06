using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafePassage.Api.Data.Migrations;

public partial class AddUserApplicationShortcuts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "UserApplicationShortcuts",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                UserId = table.Column<Guid>(nullable: false),
                Name = table.Column<string>(maxLength: 120, nullable: false),
                Description = table.Column<string>(maxLength: 500, nullable: false),
                LaunchUrl = table.Column<string>(maxLength: 2048, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserApplicationShortcuts", shortcut => shortcut.Id);
                table.ForeignKey(
                    name: "FK_UserApplicationShortcuts_Users_UserId",
                    column: shortcut => shortcut.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_UserApplicationShortcuts_UserId_CreatedAt",
            table: "UserApplicationShortcuts",
            columns: new[] { "UserId", "CreatedAt" });
        migrationBuilder.CreateIndex(
            name: "IX_UserApplicationShortcuts_UserId_Name",
            table: "UserApplicationShortcuts",
            columns: new[] { "UserId", "Name" },
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "UserApplicationShortcuts");
}

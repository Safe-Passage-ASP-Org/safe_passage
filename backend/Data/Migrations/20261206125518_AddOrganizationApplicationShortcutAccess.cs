using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SafePassage.Api.Data.Migrations;

public partial class AddOrganizationApplicationShortcutAccess : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OrganizationApplicationShortcutAccesses",
            columns: table => new
            {
                OrganizationId = table.Column<Guid>(type: "TEXT", nullable: false),
                ShortcutId = table.Column<Guid>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrganizationApplicationShortcutAccesses", x => new { x.OrganizationId, x.ShortcutId });
                table.ForeignKey(
                    name: "FK_OrganizationApplicationShortcutAccesses_Organizations_OrganizationId",
                    column: x => x.OrganizationId,
                    principalTable: "Organizations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_OrganizationApplicationShortcutAccesses_UserApplicationShortcuts_ShortcutId",
                    column: x => x.ShortcutId,
                    principalTable: "UserApplicationShortcuts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OrganizationApplicationShortcutAccesses_ShortcutId",
            table: "OrganizationApplicationShortcutAccesses",
            column: "ShortcutId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "OrganizationApplicationShortcutAccesses");
    }
}

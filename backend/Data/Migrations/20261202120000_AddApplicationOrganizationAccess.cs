using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SafePassage.Api.Data;

#nullable disable

namespace SafePassage.Api.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261202120000_AddApplicationOrganizationAccess")]
public partial class AddApplicationOrganizationAccess : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ApplicationOrganizationAccesses",
            columns: table => new
            {
                ApplicationId = table.Column<Guid>(nullable: false),
                OrganizationId = table.Column<Guid>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApplicationOrganizationAccesses", access => new { access.ApplicationId, access.OrganizationId });
                table.ForeignKey(
                    name: "FK_ApplicationOrganizationAccesses_Applications_ApplicationId",
                    column: access => access.ApplicationId,
                    principalTable: "Applications",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ApplicationOrganizationAccesses_Organizations_OrganizationId",
                    column: access => access.OrganizationId,
                    principalTable: "Organizations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ApplicationOrganizationAccesses_OrganizationId",
            table: "ApplicationOrganizationAccesses",
            column: "OrganizationId");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "ApplicationOrganizationAccesses");
}

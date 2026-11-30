using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SafePassage.Api.Data;

#nullable disable

namespace SafePassage.Api.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261130103000_AddOrganizations")]
public partial class AddOrganizations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Organizations",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                Name = table.Column<string>(maxLength: 120, nullable: false),
                Description = table.Column<string>(maxLength: 1000, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                IsActive = table.Column<bool>(nullable: false, defaultValue: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Organizations", organization => organization.Id);
            });

        migrationBuilder.CreateTable(
            name: "OrganizationMemberships",
            columns: table => new
            {
                OrganizationId = table.Column<Guid>(nullable: false),
                UserId = table.Column<Guid>(nullable: false),
                Role = table.Column<string>(maxLength: 32, nullable: false),
                Status = table.Column<string>(maxLength: 32, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                JoinedAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey(
                    "PK_OrganizationMemberships",
                    membership => new { membership.OrganizationId, membership.UserId });
                table.CheckConstraint(
                    "CK_OrganizationMemberships_Role",
                    "\"Role\" IN ('Owner', 'Manager', 'Member')");
                table.CheckConstraint(
                    "CK_OrganizationMemberships_Status",
                    "\"Status\" IN ('Invited', 'Active', 'Revoked')");
                table.ForeignKey(
                    name: "FK_OrganizationMemberships_Organizations_OrganizationId",
                    column: membership => membership.OrganizationId,
                    principalTable: "Organizations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_OrganizationMemberships_Users_UserId",
                    column: membership => membership.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Organizations_IsActive_CreatedAt",
            table: "Organizations",
            columns: new[] { "IsActive", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_OrganizationMemberships_OrganizationId_Status",
            table: "OrganizationMemberships",
            columns: new[] { "OrganizationId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_OrganizationMemberships_UserId_Status",
            table: "OrganizationMemberships",
            columns: new[] { "UserId", "Status" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "OrganizationMemberships");
        migrationBuilder.DropTable(name: "Organizations");
    }
}

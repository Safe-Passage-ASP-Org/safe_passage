using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SafePassage.Api.Data;

#nullable disable

namespace SafePassage.Api.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261202133000_AddProtectedAdminLoginOtp")]
public partial class AddProtectedAdminLoginOtp : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(
            name: "ProtectedOtpCode",
            table: "AdminLoginTokens",
            type: "TEXT",
            maxLength: 128,
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "ProtectedOtpCode", table: "AdminLoginTokens");
}

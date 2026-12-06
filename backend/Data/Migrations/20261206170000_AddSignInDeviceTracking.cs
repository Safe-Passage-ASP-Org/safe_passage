using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SafePassage.Api.Data;

#nullable disable

namespace SafePassage.Api.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261206170000_AddSignInDeviceTracking")]
public partial class AddSignInDeviceTracking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "RequestDeviceId",
            table: "MfaSessions",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SignInActivityRecordedAt",
            table: "MfaSessions",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "RequestDeviceId", table: "MfaSessions");
        migrationBuilder.DropColumn(name: "SignInActivityRecordedAt", table: "MfaSessions");
    }
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SafePassage.Api.Data;

#nullable disable

namespace SafePassage.Api.Data.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261206150000_AddDeviceSigningKeyRecoveryTokens")]
public partial class AddDeviceSigningKeyRecoveryTokens : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DeviceSigningKeyRecoveryTokens",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                UserId = table.Column<Guid>(nullable: false),
                DeviceId = table.Column<string>(maxLength: 256, nullable: false),
                OtpHash = table.Column<string>(maxLength: 512, nullable: false),
                FailedAttempts = table.Column<int>(nullable: false, defaultValue: 0),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(nullable: false),
                UsedAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeviceSigningKeyRecoveryTokens", x => x.Id);
                table.ForeignKey(
                    name: "FK_DeviceSigningKeyRecoveryTokens_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DeviceSigningKeyRecoveryTokens_UserId_DeviceId_ExpiresAt",
            table: "DeviceSigningKeyRecoveryTokens",
            columns: new[] { "UserId", "DeviceId", "ExpiresAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "DeviceSigningKeyRecoveryTokens");
}

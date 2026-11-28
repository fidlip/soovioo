using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Soovioo.Api.Migrations
{
    /// <inheritdoc />
    public partial class RemoveSuperAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SupportSessions_Users_SuperAdminUserId",
                table: "SupportSessions");

            // The built-in SuperAdmin carries the support sessions on as the
            // support carrier; the other SuperAdmins can't log in any more
            // (no password, no school to log in at), their sessions are over.
            migrationBuilder.Sql("""
                UPDATE "Users" SET "Username" = 'podpora', "PasswordHash" = '', "MustChangePassword" = false
                WHERE "SchoolId" IS NULL AND "Username" = 'superadmin';
                UPDATE "Users" SET "PasswordHash" = '' WHERE "SchoolId" IS NULL;
                DELETE FROM "RefreshTokens" WHERE "UserId" IN (SELECT "Id" FROM "Users" WHERE "SchoolId" IS NULL);
                DELETE FROM "Notifications" WHERE "UserId" IN (SELECT "Id" FROM "Users" WHERE "SchoolId" IS NULL);
                """);

            // NotificationType.SupportTicket (the SuperAdmins') is gone.
            migrationBuilder.Sql("""
                DELETE FROM "Notifications" WHERE "Type" = 'SupportTicket';
                UPDATE "Schools" SET "ForcedEmailNotifications" = array_remove("ForcedEmailNotifications", 'SupportTicket');
                UPDATE "Users" SET
                    "MutedNotifications" = array_remove("MutedNotifications", 'SupportTicket'),
                    "MutedEmailNotifications" = array_remove("MutedEmailNotifications", 'SupportTicket'),
                    "MutedPushNotifications" = array_remove("MutedPushNotifications", 'SupportTicket');
                """);

            migrationBuilder.DropColumn(
                name: "IsSuperAdmin",
                table: "Users");

            migrationBuilder.RenameColumn(
                name: "SuperAdminUsername",
                table: "SupportSessions",
                newName: "OperatorName");

            migrationBuilder.RenameColumn(
                name: "SuperAdminUserId",
                table: "SupportSessions",
                newName: "CarrierUserId");

            migrationBuilder.RenameIndex(
                name: "IX_SupportSessions_SuperAdminUserId",
                table: "SupportSessions",
                newName: "IX_SupportSessions_CarrierUserId");

            migrationBuilder.AddForeignKey(
                name: "FK_SupportSessions_Users_CarrierUserId",
                table: "SupportSessions",
                column: "CarrierUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SupportSessions_Users_CarrierUserId",
                table: "SupportSessions");

            migrationBuilder.RenameColumn(
                name: "OperatorName",
                table: "SupportSessions",
                newName: "SuperAdminUsername");

            migrationBuilder.RenameColumn(
                name: "CarrierUserId",
                table: "SupportSessions",
                newName: "SuperAdminUserId");

            migrationBuilder.RenameIndex(
                name: "IX_SupportSessions_CarrierUserId",
                table: "SupportSessions",
                newName: "IX_SupportSessions_SuperAdminUserId");

            migrationBuilder.AddColumn<bool>(
                name: "IsSuperAdmin",
                table: "Users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddForeignKey(
                name: "FK_SupportSessions_Users_SuperAdminUserId",
                table: "SupportSessions",
                column: "SuperAdminUserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}

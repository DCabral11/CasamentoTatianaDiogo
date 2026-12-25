using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CasamentoTatianaDiogo.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AllowSharedRsvpEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RsvpInvitationContacts_Channel_NormalizedContact",
                table: "RsvpInvitationContacts");

            // Bring the existing column into line with the application's 250-character limit.
            migrationBuilder.AlterColumn<string>(
                name: "DisplayName",
                table: "Guests",
                type: "character varying(250)",
                maxLength: 250,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(220)",
                oldMaxLength: 220);

            // FAQ defaults also changed in the model before this migration. Keep existing
            // page settings, which administrators may have customised, untouched.
            migrationBuilder.CreateIndex(
                name: "IX_RsvpInvitationContacts_Channel_NormalizedContact",
                table: "RsvpInvitationContacts",
                columns: new[] { "Channel", "NormalizedContact" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RsvpInvitationContacts_Channel_NormalizedContact",
                table: "RsvpInvitationContacts");

            migrationBuilder.AlterColumn<string>(
                name: "DisplayName",
                table: "Guests",
                type: "character varying(220)",
                maxLength: 220,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(250)",
                oldMaxLength: 250);

            migrationBuilder.CreateIndex(
                name: "IX_RsvpInvitationContacts_Channel_NormalizedContact",
                table: "RsvpInvitationContacts",
                columns: new[] { "Channel", "NormalizedContact" },
                unique: true);
        }
    }
}

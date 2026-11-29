using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SocklessMail.Api.Data.Migrations;

/// <inheritdoc />
public partial class _20261129174430_SmtpLogin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ProtectedSmtpCredential",
            table: "accounts",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SmtpUsername",
            table: "accounts",
            type: "TEXT",
            maxLength: 320,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ProtectedSmtpCredential",
            table: "accounts");

        migrationBuilder.DropColumn(
            name: "SmtpUsername",
            table: "accounts");
    }
}

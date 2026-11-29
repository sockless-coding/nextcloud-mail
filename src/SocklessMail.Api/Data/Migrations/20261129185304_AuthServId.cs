using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SocklessMail.Api.Data.Migrations;

/// <inheritdoc />
public partial class _20261129185304_AuthServId : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AuthServId",
            table: "accounts",
            type: "TEXT",
            maxLength: 253,
            nullable: true);

        // Logo verdicts cached when the topmost Authentication-Results header counted, whoever wrote
        // it, are made again once the account's server is learnt (FolderCache.FillBimiAsync).
        migrationBuilder.Sql("UPDATE messages SET BimiDomain = NULL;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AuthServId",
            table: "accounts");
    }
}

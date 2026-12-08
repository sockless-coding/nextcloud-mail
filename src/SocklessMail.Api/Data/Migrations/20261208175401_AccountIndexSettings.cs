using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SocklessMail.Api.Data.Migrations;

/// <inheritdoc />
public partial class _20261208175401_AccountIndexSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "account_index_settings",
            columns: table => new
            {
                AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                OwnerUserId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                Months = table.Column<int>(type: "INTEGER", nullable: true),
                ExcludedUses = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                ExcludedFolders = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account_index_settings", x => x.AccountId);
                table.ForeignKey(
                    name: "FK_account_index_settings_accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_index_settings");
    }
}

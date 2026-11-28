using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SocklessMail.Api.Data.Migrations;

/// <inheritdoc />
public partial class _20261128193522_LinkedTasks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "linked_tasks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                OwnerUserId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                AccountId = table.Column<Guid>(type: "TEXT", nullable: false),
                MessageIdHeader = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                FolderName = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                UidValidity = table.Column<uint>(type: "INTEGER", nullable: false),
                Uid = table.Column<uint>(type: "INTEGER", nullable: false),
                CalendarId = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                ObjectName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                TaskUid = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                ETag = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                Due = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                Completed = table.Column<bool>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                CheckedAt = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_linked_tasks", x => x.Id);
                table.ForeignKey(
                    name: "FK_linked_tasks_accounts_AccountId",
                    column: x => x.AccountId,
                    principalTable: "accounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_linked_tasks_AccountId_MessageIdHeader",
            table: "linked_tasks",
            columns: new[] { "AccountId", "MessageIdHeader" });

        migrationBuilder.CreateIndex(
            name: "IX_linked_tasks_OwnerUserId_CreatedAt",
            table: "linked_tasks",
            columns: new[] { "OwnerUserId", "CreatedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "linked_tasks");
    }
}

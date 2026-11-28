using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SocklessMail.Api.Data.Migrations;

/// <inheritdoc />
public partial class _20261128200116_TaskReminders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AppLink",
            table: "linked_tasks",
            type: "TEXT",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "From",
            table: "linked_tasks",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]");

        migrationBuilder.AddColumn<string>(
            name: "Language",
            table: "linked_tasks",
            type: "TEXT",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "MessageDate",
            table: "linked_tasks",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<long>(
            name: "RemindAt",
            table: "linked_tasks",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "RemindBefore",
            table: "linked_tasks",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RemindedKey",
            table: "linked_tasks",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Subject",
            table: "linked_tasks",
            type: "TEXT",
            maxLength: 1001,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "TimeZone",
            table: "linked_tasks",
            type: "TEXT",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_linked_tasks_RemindAt",
            table: "linked_tasks",
            column: "RemindAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_linked_tasks_RemindAt",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "AppLink",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "From",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "Language",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "MessageDate",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "RemindAt",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "RemindBefore",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "RemindedKey",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "Subject",
            table: "linked_tasks");

        migrationBuilder.DropColumn(
            name: "TimeZone",
            table: "linked_tasks");
    }
}

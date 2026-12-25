using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatDo.Data.Migrations
{
    /// <inheritdoc />
    public partial class TaskDuration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DurationMinutes",
                schema: "matdo",
                table: "Task",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PlannedAt",
                schema: "matdo",
                table: "Task",
                type: "timestamp without time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DurationMinutes",
                schema: "matdo",
                table: "Task");

            migrationBuilder.DropColumn(
                name: "PlannedAt",
                schema: "matdo",
                table: "Task");
        }
    }
}

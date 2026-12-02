using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MatDo.Data.Migrations
{
    /// <inheritdoc />
    public partial class SystemLook : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Look",
                table: "SystemSetting",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "airy");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Look",
                table: "SystemSetting");
        }
    }
}

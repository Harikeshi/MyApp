using MyApp.AiChatApi.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyApp.AiChatApi.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AiChatDbContext))]
    [Migration("20261123120000_AddModelAccessAndLimits")]
    public partial class AddModelAccessAndLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AllowedEmail",
                table: "Models",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MonthlyTokenLimit",
                table: "Models",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllowedEmail",
                table: "Models");

            migrationBuilder.DropColumn(
                name: "MonthlyTokenLimit",
                table: "Models");
        }
    }
}

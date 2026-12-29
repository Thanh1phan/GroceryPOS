using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GroceryPOS.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddSalePromotions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PromotionCode",
                table: "SaleLines",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PromotionDiscount",
                table: "SaleLines",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "PromotionId",
                table: "SaleLines",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PromotionName",
                table: "SaleLines",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PromotionCode",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "PromotionDiscount",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "PromotionId",
                table: "SaleLines");

            migrationBuilder.DropColumn(
                name: "PromotionName",
                table: "SaleLines");
        }
    }
}

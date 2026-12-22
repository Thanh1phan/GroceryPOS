using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GroceryPOS.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddSupplierReturnUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BaseUnit",
                table: "SupplierReturnLines",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "UnitFactor",
                table: "SupplierReturnLines",
                type: "int",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BaseUnit",
                table: "SupplierReturnLines");

            migrationBuilder.DropColumn(
                name: "UnitFactor",
                table: "SupplierReturnLines");
        }
    }
}

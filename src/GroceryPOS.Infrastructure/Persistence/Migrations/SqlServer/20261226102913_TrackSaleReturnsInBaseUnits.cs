using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GroceryPOS.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class TrackSaleReturnsInBaseUnits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ReturnedQuantity",
                table: "SaleLines",
                newName: "ReturnedBaseQuantity");

            // Returns used to be counted in the unit sold (0,042 thùng for one can); count them in base units now,
            // snapped to whole units the way ProductUnit.ToBaseQuantity restocked them.
            migrationBuilder.Sql(
                "UPDATE SaleLines SET ReturnedBaseQuantity = CASE WHEN ROUND(ReturnedBaseQuantity * UnitFactor, 0) <> 0 AND ABS(ReturnedBaseQuantity * UnitFactor - ROUND(ReturnedBaseQuantity * UnitFactor, 0)) <= 0.0005 * UnitFactor THEN ROUND(ReturnedBaseQuantity * UnitFactor, 0) ELSE ROUND(ReturnedBaseQuantity * UnitFactor, 3) END WHERE UnitFactor > 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE SaleLines SET ReturnedBaseQuantity = ROUND(ReturnedBaseQuantity / UnitFactor, 3) WHERE UnitFactor > 1;");

            migrationBuilder.RenameColumn(
                name: "ReturnedBaseQuantity",
                table: "SaleLines",
                newName: "ReturnedQuantity");
        }
    }
}

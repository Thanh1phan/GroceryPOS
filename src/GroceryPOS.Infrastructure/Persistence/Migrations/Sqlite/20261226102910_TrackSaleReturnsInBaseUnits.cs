using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GroceryPOS.Infrastructure.Persistence.Migrations.Sqlite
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
                "UPDATE SaleLines SET ReturnedBaseQuantity = CAST(CASE WHEN ROUND(CAST(ReturnedBaseQuantity AS REAL) * UnitFactor) <> 0 AND ABS(CAST(ReturnedBaseQuantity AS REAL) * UnitFactor - ROUND(CAST(ReturnedBaseQuantity AS REAL) * UnitFactor)) <= 0.0005 * UnitFactor THEN ROUND(CAST(ReturnedBaseQuantity AS REAL) * UnitFactor) ELSE ROUND(CAST(ReturnedBaseQuantity AS REAL) * UnitFactor, 3) END AS TEXT) WHERE UnitFactor > 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE SaleLines SET ReturnedBaseQuantity = CAST(ROUND(CAST(ReturnedBaseQuantity AS REAL) / UnitFactor, 3) AS TEXT) WHERE UnitFactor > 1;");

            migrationBuilder.RenameColumn(
                name: "ReturnedBaseQuantity",
                table: "SaleLines",
                newName: "ReturnedQuantity");
        }
    }
}

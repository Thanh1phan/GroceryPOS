using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GroceryPOS.Infrastructure.Persistence.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class AddShiftDebtRefunds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Totals_DebtRefunds",
                table: "Shifts",
                type: "TEXT",
                precision: 18,
                scale: 3,
                nullable: true);

            // Shifts already closed: without a value EF would read their whole frozen totals as missing.
            migrationBuilder.Sql("UPDATE Shifts SET Totals_DebtRefunds = '0.0' WHERE Totals_SalesCount IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Totals_DebtRefunds",
                table: "Shifts");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MapAdjustmentKindsToBDMv1Purposes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_adjustments_kind_valid",
                schema: "public",
                table: "inventory_adjustments");

            // BDM v1.2.0: existing Quantity rows split by their count source. A row linked to an
            // inventory count becomes a count variance; a row without one becomes a direct correction.
            migrationBuilder.Sql(
                """
                UPDATE public.inventory_adjustments
                SET adjustment_kind = 'CountVariance'
                WHERE adjustment_kind = 'Quantity' AND count_id IS NOT NULL;

                UPDATE public.inventory_adjustments
                SET adjustment_kind = 'DirectCorrection'
                WHERE adjustment_kind = 'Quantity' AND count_id IS NULL;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_adjustments_kind_valid",
                schema: "public",
                table: "inventory_adjustments",
                sql: "adjustment_kind IN ('CountVariance', 'DirectCorrection', 'Disposal')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_adjustments_kind_valid",
                schema: "public",
                table: "inventory_adjustments");

            migrationBuilder.Sql(
                """
                UPDATE public.inventory_adjustments
                SET adjustment_kind = 'Quantity'
                WHERE adjustment_kind IN ('CountVariance', 'DirectCorrection');
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_adjustments_kind_valid",
                schema: "public",
                table: "inventory_adjustments",
                sql: "adjustment_kind IN ('Quantity', 'Disposal')");
        }
    }
}

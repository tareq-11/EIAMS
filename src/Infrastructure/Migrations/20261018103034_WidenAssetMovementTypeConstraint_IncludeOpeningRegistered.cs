using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WidenAssetMovementTypeConstraint_IncludeOpeningRegistered : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_asset_movement_history_type_valid",
                schema: "public",
                table: "asset_movement_history");

            migrationBuilder.AddCheckConstraint(
                name: "ck_asset_movement_history_type_valid",
                schema: "public",
                table: "asset_movement_history",
                sql: "movement_type IN ('Received', 'Transferred', 'Issued', 'Returned', 'Disposed', 'OpeningRegistered')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_asset_movement_history_type_valid",
                schema: "public",
                table: "asset_movement_history");

            migrationBuilder.AddCheckConstraint(
                name: "ck_asset_movement_history_type_valid",
                schema: "public",
                table: "asset_movement_history",
                sql: "movement_type IN ('Received', 'Transferred', 'Issued', 'Returned', 'Disposed')");
        }
    }
}

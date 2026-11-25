using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MaterialUnitConversionHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_material_unit_conversions_material_id_from_unit_id",
                schema: "public",
                table: "material_unit_conversions");

            migrationBuilder.AddColumn<int>(
                name: "row_version",
                schema: "public",
                table: "material_unit_conversions",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "public",
                table: "material_unit_conversions",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Active");

            migrationBuilder.Sql(
                "UPDATE public.material_unit_conversions SET status = 'Active', row_version = 1;");

            migrationBuilder.CreateIndex(
                name: "ix_material_unit_conversions_material_id_from_unit_id",
                schema: "public",
                table: "material_unit_conversions",
                columns: new[] { "material_id", "from_unit_id" },
                unique: true,
                filter: "status = 'Active'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_material_unit_conversions_row_version_positive",
                schema: "public",
                table: "material_unit_conversions",
                sql: "row_version > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_material_unit_conversions_status_valid",
                schema: "public",
                table: "material_unit_conversions",
                sql: "status IN ('Active', 'Archived')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Guard before any DDL: archived rows, changed token state, or duplicate keys created
            // across archived history cannot be represented by the previous single-row schema.
            migrationBuilder.Sql(
                @"DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM public.material_unit_conversions
        WHERE status <> 'Active' OR row_version <> 1
        LIMIT 1
    ) THEN
        RAISE EXCEPTION 'material-unit-conversion-history-not-representable';
    END IF;

    IF EXISTS (
        SELECT 1 FROM public.material_unit_conversions
        GROUP BY material_id, from_unit_id
        HAVING COUNT(*) > 1
    ) THEN
        RAISE EXCEPTION 'material-unit-conversion-duplicate-active-key';
    END IF;
END $$;");

            migrationBuilder.DropIndex(
                name: "ix_material_unit_conversions_material_id_from_unit_id",
                schema: "public",
                table: "material_unit_conversions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_material_unit_conversions_row_version_positive",
                schema: "public",
                table: "material_unit_conversions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_material_unit_conversions_status_valid",
                schema: "public",
                table: "material_unit_conversions");

            migrationBuilder.DropColumn(
                name: "row_version",
                schema: "public",
                table: "material_unit_conversions");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "public",
                table: "material_unit_conversions");

            migrationBuilder.CreateIndex(
                name: "ix_material_unit_conversions_material_id_from_unit_id",
                schema: "public",
                table: "material_unit_conversions",
                columns: new[] { "material_id", "from_unit_id" },
                unique: true);
        }
    }
}

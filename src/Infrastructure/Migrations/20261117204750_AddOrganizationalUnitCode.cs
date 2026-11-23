using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOrganizationalUnitCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "code",
                schema: "public",
                table: "organizational_units",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");
            // The empty-string default exists only to backfill the existing rows.
            // The column must not keep a runtime default because the code is mandatory on creation.
            migrationBuilder.Sql("ALTER TABLE public.organizational_units ALTER COLUMN code DROP DEFAULT;");

            migrationBuilder.CreateIndex(
                name: "ix_organizational_units_site_id_code",
                schema: "public",
                table: "organizational_units",
                columns: new[] { "site_id", "code" },
                unique: true,
                filter: "status = 'Active'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_organizational_units_site_id_code",
                schema: "public",
                table: "organizational_units");

            migrationBuilder.DropColumn(
                name: "code",
                schema: "public",
                table: "organizational_units");
        }
    }
}

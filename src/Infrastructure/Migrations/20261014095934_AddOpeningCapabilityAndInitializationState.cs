using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOpeningCapabilityAndInitializationState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
            name: "ck_warehouse_capability_operations_operation_type_valid",
            schema: "public",
            table: "warehouse_capability_operations");

            migrationBuilder.AddColumn<DateOnly>(
            name: "opening_as_of_date",
            schema: "public",
            table: "warehouse_documents",
            type: "date",
            nullable: true);

            migrationBuilder.AddColumn<bool>(
                        name: "opening_is_zero_stock",
                        schema: "public",
                        table: "warehouse_documents",
                        type: "boolean",
                        nullable: false,
                        defaultValue: false);

                    migrationBuilder.Sql(
                        """
                        ALTER TABLE public.warehouse_documents
                        ADD CONSTRAINT ck_warehouse_documents_opening_as_of_date_required
                        CHECK (document_type <> 'Opening' OR opening_as_of_date IS NOT NULL);
                        """);

                    migrationBuilder.CreateTable(
            name: "warehouse_initialization_states",
            schema: "public",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                as_of_date = table.Column<DateOnly>(type: "date", nullable: false),
                is_zero_stock = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                initialized_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                reversed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                initialized_by = table.Column<Guid>(type: "uuid", nullable: true),
                reversed_by = table.Column<Guid>(type: "uuid", nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                row_version = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_warehouse_initialization_states", x => x.id);
                table.CheckConstraint("ck_warehouse_initialization_state_status_valid", "status IN ('Initialized', 'Reversed')");
                table.ForeignKey(
                    name: "fk_warehouse_initialization_states_warehouses_warehouse_id",
                    column: x => x.warehouse_id,
                    principalSchema: "public",
                    principalTable: "warehouses",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

            migrationBuilder.AddCheckConstraint(
            name: "ck_warehouse_capability_operations_operation_type_valid",
            schema: "public",
            table: "warehouse_capability_operations",
            sql: "operation_type IN ('Receiving', 'Issue', 'Transfer', 'Count', 'Return', 'Adjustment', 'Opening')");

            migrationBuilder.CreateIndex(
            name: "ix_warehouse_initialization_states_warehouse_id",
            schema: "public",
            table: "warehouse_initialization_states",
            column: "warehouse_id",
            unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                        name: "warehouse_initialization_states",
                        schema: "public");

                    migrationBuilder.DropCheckConstraint(
                        name: "ck_warehouse_documents_opening_as_of_date_required",
                        schema: "public",
                        table: "warehouse_documents");

                    migrationBuilder.DropCheckConstraint(
                        name: "ck_warehouse_capability_operations_operation_type_valid",
                        schema: "public",
                        table: "warehouse_capability_operations");

            migrationBuilder.DropColumn(
            name: "opening_as_of_date",
            schema: "public",
            table: "warehouse_documents");

            migrationBuilder.DropColumn(
            name: "opening_is_zero_stock",
            schema: "public",
            table: "warehouse_documents");

            migrationBuilder.AddCheckConstraint(
            name: "ck_warehouse_capability_operations_operation_type_valid",
            schema: "public",
            table: "warehouse_capability_operations",
            sql: "operation_type IN ('Receiving', 'Issue', 'Transfer', 'Count', 'Return', 'Adjustment')");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryBalanceRepairPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                schema: "public",
                table: "permissions",
                columns: new[] { "id", "code", "description", "description_ar", "name_ar" },
                values: new object[,]
                {
                    { new Guid("00000000-0000-0000-0000-000000000231"), "inventory.balance.verify", "Preview inventory balance mismatches within the authorized warehouse scope.", "معاينة فروقات ذاكرة الأرصدة مقارنةً بسجل الحركات ضمن نطاق المستودعات المصرح بها.", "معاينة فروقات الأرصدة" },
                    { new Guid("00000000-0000-0000-0000-000000000232"), "inventory.balance.repair", "Repair selected balance mismatches with an explicit reason and confirmation.", "إصلاح فروقات محددة بعد التحقق منها وإدخال سبب وتأكيد صريحين.", "إصلاح فروقات الأرصدة" }
                });

            migrationBuilder.InsertData(
                schema: "public",
                table: "permission_allowed_scope_types",
                columns: new[] { "permission_id", "scope_type" },
                values: new object[,]
                {
                    { new Guid("00000000-0000-0000-0000-000000000231"), "Enterprise" },
                    { new Guid("00000000-0000-0000-0000-000000000231"), "Site" },
                    { new Guid("00000000-0000-0000-0000-000000000231"), "Warehouse" },
                    { new Guid("00000000-0000-0000-0000-000000000232"), "Warehouse" }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "public",
                table: "permission_allowed_scope_types",
                keyColumns: new[] { "permission_id", "scope_type" },
                keyValues: new object[] { new Guid("00000000-0000-0000-0000-000000000231"), "Enterprise" });

            migrationBuilder.DeleteData(
                schema: "public",
                table: "permission_allowed_scope_types",
                keyColumns: new[] { "permission_id", "scope_type" },
                keyValues: new object[] { new Guid("00000000-0000-0000-0000-000000000231"), "Site" });

            migrationBuilder.DeleteData(
                schema: "public",
                table: "permission_allowed_scope_types",
                keyColumns: new[] { "permission_id", "scope_type" },
                keyValues: new object[] { new Guid("00000000-0000-0000-0000-000000000231"), "Warehouse" });

            migrationBuilder.DeleteData(
                schema: "public",
                table: "permission_allowed_scope_types",
                keyColumns: new[] { "permission_id", "scope_type" },
                keyValues: new object[] { new Guid("00000000-0000-0000-0000-000000000232"), "Warehouse" });

            migrationBuilder.DeleteData(
                schema: "public",
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-000000000231"));

            migrationBuilder.DeleteData(
                schema: "public",
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-000000000232"));
        }
    }
}

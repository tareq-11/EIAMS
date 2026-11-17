using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Harden_Inventory_Counts_1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "abort_reason",
                schema: "public",
                table: "inventory_counts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "freeze_policy_reason",
                schema: "public",
                table: "inventory_counts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.InsertData(
                schema: "public",
                table: "permissions",
                columns: new[] { "id", "code", "description", "description_ar", "name_ar" },
                values: new object[] { new Guid("00000000-0000-0000-0000-000000000230"), "count.abort", "Abort in-progress inventory counts.", "إلغاء جلسة جرد جارية مع تسجيل سبب الإلغاء.", "إلغاء الجرد" });

            migrationBuilder.InsertData(
                schema: "public",
                table: "permission_allowed_scope_types",
                columns: new[] { "permission_id", "scope_type" },
                values: new object[] { new Guid("00000000-0000-0000-0000-000000000230"), "Warehouse" });

            // B13: the route-permission matrix gives WH_MGR count.enter next to count.view,
            // plan, complete and close: the manager who closes a count must be able to supply the
            // variance reasons the server demands before Close.
            migrationBuilder.InsertData(
                schema: "public",
                table: "role_permissions",
                columns: new[] { "permission_id", "role_id" },
                values: new object[] { new Guid("00000000-0000-0000-0000-000000000223"), new Guid("00000000-0000-0000-0000-000000000003") });

            // A4 (RESOLUTION-011): count.abort belongs to the warehouse manager role. SYSTEM_ADMIN
            // is deliberately structural-only and holds no count.* permission, so it can never
            // abort a count it is not even allowed to read.
            migrationBuilder.InsertData(
                schema: "public",
                table: "role_permissions",
                columns: new[] { "permission_id", "role_id" },
                values: new object[] { new Guid("00000000-0000-0000-0000-000000000230"), new Guid("00000000-0000-0000-0000-000000000003") });

            // RESOLUTION-065: the two CHECK constraints added below are NOT-NULL-equivalent over
            // pre-existing rows, so they must be backfilled before they are created. The backfill
            // is idempotent and a no-op on a database that has no legacy rows.
            migrationBuilder.Sql(
                """
                SET CONSTRAINTS ALL IMMEDIATE;
                UPDATE public.inventory_counts SET abort_reason = 'Legacy abort recorded before count hardening (2026-10-21); the original reason was not captured.' WHERE status = 'Aborted' AND abort_reason IS NULL;
                UPDATE public.inventory_counts SET freeze_policy_reason = 'Legacy freeze policy recorded before count hardening (2026-10-21); the original reason was not captured.' WHERE freeze_policy <> 'SoftFreeze' AND freeze_policy_reason IS NULL;
                """);
            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_counts_abort_reason",
                schema: "public",
                table: "inventory_counts",
                sql: "(status = 'Aborted' AND abort_reason IS NOT NULL AND abort_reason <> '' AND char_length(abort_reason) <= 500) OR (status <> 'Aborted' AND abort_reason IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_counts_freeze_policy_reason",
                schema: "public",
                table: "inventory_counts",
                sql: "(freeze_policy = 'SoftFreeze' AND freeze_policy_reason IS NULL) OR (freeze_policy <> 'SoftFreeze' AND freeze_policy_reason IS NOT NULL AND freeze_policy_reason <> '' AND char_length(freeze_policy_reason) <= 500)");

            // A10: actual_quantity/difference may only change while the parent count is
            // InProgress; the persisted variance_reason stays reviewable while InProgress or
            // Completed. Membership (insert/delete, identity and snapshot immutability) keeps the
            // previous rules from MakeInventoryCountMembershipImmutable.
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION public.guard_inventory_count_line_membership()
                RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE parent_status text;
                BEGIN
                    SELECT status INTO parent_status
                    FROM public.inventory_counts
                    WHERE id = CASE WHEN TG_OP = 'DELETE' THEN OLD.count_id ELSE NEW.count_id END
                    FOR UPDATE;

                    IF parent_status IS NULL THEN
                        RAISE EXCEPTION 'inventory-count-membership-parent-missing';
                    END IF;

                    IF TG_OP = 'INSERT' THEN
                        IF parent_status <> 'Planned' THEN
                            RAISE EXCEPTION 'inventory-count-membership-locked';
                        END IF;
                        RETURN NEW;
                    ELSIF TG_OP = 'DELETE' THEN
                        IF parent_status <> 'Planned' THEN
                            RAISE EXCEPTION 'inventory-count-membership-locked';
                        END IF;
                        RETURN OLD;
                    ELSE
                        IF OLD.count_id IS DISTINCT FROM NEW.count_id
                           OR OLD.material_id IS DISTINCT FROM NEW.material_id
                           OR OLD.asset_id IS DISTINCT FROM NEW.asset_id
                           OR OLD.snapshot_quantity IS DISTINCT FROM NEW.snapshot_quantity THEN
                            RAISE EXCEPTION 'inventory-count-membership-immutable';
                        END IF;
                        IF (OLD.actual_quantity IS DISTINCT FROM NEW.actual_quantity
                            OR OLD.difference IS DISTINCT FROM NEW.difference)
                           AND parent_status <> 'InProgress' THEN
                            RAISE EXCEPTION 'inventory-count-line-actuals-locked';
                        END IF;
                        IF OLD.variance_reason IS DISTINCT FROM NEW.variance_reason
                           AND parent_status NOT IN ('InProgress', 'Completed') THEN
                            RAISE EXCEPTION 'inventory-count-line-terminal';
                        END IF;
                        RETURN NEW;
                    END IF;
                END;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A10 rollback: restore the previous (looser) membership guard from
            // MakeInventoryCountMembershipImmutable so the down path leaves the schema as it was.
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION public.guard_inventory_count_line_membership()
                RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE parent_status text;
                BEGIN
                    SELECT status INTO parent_status
                    FROM public.inventory_counts
                    WHERE id = CASE WHEN TG_OP = 'DELETE' THEN OLD.count_id ELSE NEW.count_id END
                    FOR UPDATE;

                    IF parent_status IS NULL THEN
                        RAISE EXCEPTION 'inventory-count-membership-parent-missing';
                    END IF;

                    IF TG_OP = 'INSERT' THEN
                        IF parent_status <> 'Planned' THEN
                            RAISE EXCEPTION 'inventory-count-membership-locked';
                        END IF;
                        RETURN NEW;
                    ELSIF TG_OP = 'DELETE' THEN
                        IF parent_status <> 'Planned' THEN
                            RAISE EXCEPTION 'inventory-count-membership-locked';
                        END IF;
                        RETURN OLD;
                    ELSE
                        IF OLD.count_id IS DISTINCT FROM NEW.count_id
                           OR OLD.material_id IS DISTINCT FROM NEW.material_id
                           OR OLD.asset_id IS DISTINCT FROM NEW.asset_id
                           OR OLD.snapshot_quantity IS DISTINCT FROM NEW.snapshot_quantity THEN
                            RAISE EXCEPTION 'inventory-count-membership-immutable';
                        END IF;
                        IF (OLD.actual_quantity IS DISTINCT FROM NEW.actual_quantity
                            OR OLD.difference IS DISTINCT FROM NEW.difference
                            OR OLD.variance_reason IS DISTINCT FROM NEW.variance_reason)
                           AND parent_status NOT IN ('InProgress', 'Completed') THEN
                            RAISE EXCEPTION 'inventory-count-line-terminal';
                        END IF;
                        RETURN NEW;
                    END IF;
                END;
                $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_counts_abort_reason",
                schema: "public",
                table: "inventory_counts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_counts_freeze_policy_reason",
                schema: "public",
                table: "inventory_counts");

            migrationBuilder.DeleteData(
                schema: "public",
                table: "permission_allowed_scope_types",
                keyColumns: new[] { "permission_id", "scope_type" },
                keyValues: new object[] { new Guid("00000000-0000-0000-0000-000000000230"), "Warehouse" });

            migrationBuilder.DeleteData(
                schema: "public",
                table: "role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("00000000-0000-0000-0000-000000000223"), new Guid("00000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "public",
                table: "role_permissions",
                keyColumns: new[] { "permission_id", "role_id" },
                keyValues: new object[] { new Guid("00000000-0000-0000-0000-000000000230"), new Guid("00000000-0000-0000-0000-000000000003") });

            migrationBuilder.DeleteData(
                schema: "public",
                table: "permissions",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-000000000230"));

            migrationBuilder.DropColumn(
                name: "abort_reason",
                schema: "public",
                table: "inventory_counts");

            migrationBuilder.DropColumn(
                name: "freeze_policy_reason",
                schema: "public",
                table: "inventory_counts");
        }
    }
}

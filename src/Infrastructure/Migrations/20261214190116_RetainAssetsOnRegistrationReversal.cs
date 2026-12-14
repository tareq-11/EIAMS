using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RetainAssetsOnRegistrationReversal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_asset_movement_history_type_valid",
                schema: "public",
                table: "asset_movement_history");

            migrationBuilder.AddColumn<bool>(
                name: "is_cancelled",
                schema: "public",
                table: "assets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_asset_movement_history_type_valid",
                schema: "public",
                table: "asset_movement_history",
                sql: "movement_type IN ('Received', 'Transferred', 'Issued', 'Returned', 'Disposed', 'OpeningRegistered', 'RegistrationReversed')");

            migrationBuilder.Sql(
                """
                CREATE OR REPLACE VIEW public.v_asset_current_status AS
                SELECT
                    asset.id AS asset_id,
                    asset.material_id,
                    asset.warehouse_id,
                    asset.asset_number,
                    asset.serial_number,
                    CASE
                        WHEN asset.is_cancelled THEN 'Cancelled'
                        WHEN latest_movement.movement_type = 'Disposed' THEN 'Disposed'
                        WHEN active_custody.custody_kind = 'Personal' THEN 'InCustody'
                        WHEN active_custody.custody_kind = 'Operational' THEN 'Issued'
                        WHEN latest_movement.movement_type IN ('Received', 'Returned', 'OpeningRegistered') THEN 'InStock'
                        ELSE 'Unknown'
                    END AS current_status,
                    active_custody.id AS active_custody_id,
                    active_custody.holder_type,
                    active_custody.holder_id,
                    active_custody.custody_kind,
                    latest_movement.movement_type AS latest_movement_type,
                    latest_movement.moved_at_utc AS latest_movement_at_utc
                FROM public.assets AS asset
                LEFT JOIN LATERAL (
                    SELECT movement.movement_type, movement.moved_at_utc
                    FROM public.asset_movement_history AS movement
                    WHERE movement.asset_id = asset.id
                    ORDER BY movement.moved_at_utc DESC, movement.id DESC
                    LIMIT 1
                ) AS latest_movement ON TRUE
                LEFT JOIN LATERAL (
                    SELECT custody.id, custody.holder_type, custody.holder_id, custody.custody_kind
                    FROM public.custodies AS custody
                    WHERE custody.asset_id = asset.id AND custody.status = 'Active'
                    ORDER BY custody.from_utc DESC, custody.id DESC
                    LIMIT 1
                ) AS active_custody ON TRUE;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DO $asset01$
                BEGIN
                    -- Hold both tables through this migration transaction. The preflight and all
                    -- destructive DDL are one atomic block; concurrent registration/history writes
                    -- cannot pass between the check and the downgrade.
                    EXECUTE 'LOCK TABLE public.assets, public.asset_movement_history IN ACCESS EXCLUSIVE MODE';

                    IF EXISTS (SELECT 1 FROM public.assets WHERE is_cancelled)
                       OR EXISTS (
                           SELECT 1
                           FROM public.asset_movement_history
                           WHERE movement_type = 'RegistrationReversed')
                    THEN
                        RAISE EXCEPTION USING
                            ERRCODE = '55000',
                            MESSAGE = 'Cannot downgrade RetainAssetsOnRegistrationReversal while cancelled assets or RegistrationReversed history exist.',
                            HINT = 'Keep this migration applied. Quiesce writes and use a forward-compatible recovery migration; do not deploy an older application against cancellation data.';
                    END IF;

                    EXECUTE 'ALTER TABLE public.asset_movement_history DROP CONSTRAINT ck_asset_movement_history_type_valid';

                    EXECUTE $view$
                        CREATE OR REPLACE VIEW public.v_asset_current_status AS
                        SELECT
                            asset.id AS asset_id,
                            asset.material_id,
                            asset.warehouse_id,
                            asset.asset_number,
                            asset.serial_number,
                            CASE
                                WHEN latest_movement.movement_type = 'Disposed' THEN 'Disposed'
                                WHEN active_custody.custody_kind = 'Personal' THEN 'InCustody'
                                WHEN active_custody.custody_kind = 'Operational' THEN 'Issued'
                                WHEN latest_movement.movement_type IN ('Received', 'Returned', 'OpeningRegistered') THEN 'InStock'
                                ELSE 'Unknown'
                            END AS current_status,
                            active_custody.id AS active_custody_id,
                            active_custody.holder_type,
                            active_custody.holder_id,
                            active_custody.custody_kind,
                            latest_movement.movement_type AS latest_movement_type,
                            latest_movement.moved_at_utc AS latest_movement_at_utc
                        FROM public.assets AS asset
                        LEFT JOIN LATERAL (
                            SELECT movement.movement_type, movement.moved_at_utc
                            FROM public.asset_movement_history AS movement
                            WHERE movement.asset_id = asset.id
                            ORDER BY movement.moved_at_utc DESC, movement.id DESC
                            LIMIT 1
                        ) AS latest_movement ON TRUE
                        LEFT JOIN LATERAL (
                            SELECT custody.id, custody.holder_type, custody.holder_id, custody.custody_kind
                            FROM public.custodies AS custody
                            WHERE custody.asset_id = asset.id AND custody.status = 'Active'
                            ORDER BY custody.from_utc DESC, custody.id DESC
                            LIMIT 1
                        ) AS active_custody ON TRUE;
                    $view$;

                    EXECUTE 'ALTER TABLE public.assets DROP COLUMN is_cancelled';
                    EXECUTE 'ALTER TABLE public.asset_movement_history ADD CONSTRAINT ck_asset_movement_history_type_valid CHECK (movement_type IN (''Received'', ''Transferred'', ''Issued'', ''Returned'', ''Disposed'', ''OpeningRegistered''))';
                END
                $asset01$;
                """,
                suppressTransaction: false);
        }
    }
}

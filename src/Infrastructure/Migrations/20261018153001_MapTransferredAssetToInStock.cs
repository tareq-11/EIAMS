using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MapOpeningRegisteredAssetToInStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Assets registered by an Opening Balance carry a single
            // AssetMovementType.OpeningRegistered movement and no custody, so the view must map
            // that movement to InStock. Without it every Opening-introduced asset derived Unknown,
            // which hid it from the disposal picker and rejected disposal posting.
            // CREATE OR REPLACE VIEW is non-destructive: no table or data rewrite, and existing
            // rows recompute their status on read.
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
                        WHEN latest_movement.movement_type = 'Disposed' THEN 'Disposed'
                        WHEN active_custody.custody_kind = 'Personal' THEN 'InCustody'
                        WHEN active_custody.custody_kind = 'Operational' THEN 'Issued'
                        WHEN latest_movement.movement_type IN ('Received', 'Returned', 'OpeningRegistered', 'Transferred') THEN 'InStock'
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
                        WHEN latest_movement.movement_type IN ('Received', 'Returned') THEN 'InStock'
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
    }
}

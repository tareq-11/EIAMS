using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MapTransferredAssetToInStock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A warehouse transfer changes location, not the asset's availability. Keep the
            // derived current-status view aligned with TransferPostingStrategy's Transferred
            // movement so the destination can select the asset for a later transfer.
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
                        WHEN latest_movement.movement_type IN ('Received', 'Returned', 'Transferred', 'OpeningRegistered') THEN 'InStock'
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
    }
}

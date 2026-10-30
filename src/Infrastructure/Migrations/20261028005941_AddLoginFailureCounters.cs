using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLoginFailureCounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "login_failure_counters",
                schema: "public",
                columns: table => new
                {
                    pair_key = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    window_started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    failed_count = table.Column<int>(type: "integer", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_login_failure_counters", x => x.pair_key);
                    table.CheckConstraint("ck_login_failure_counters_failed_count", "failed_count > 0");
                    table.CheckConstraint("ck_login_failure_counters_pair_key_length", "length(pair_key) = 64");
                    table.CheckConstraint("ck_login_failure_counters_window", "expires_at_utc > window_started_at_utc");
                });

            migrationBuilder.CreateIndex(
                name: "ix_login_failure_counters_expires_at_utc",
                schema: "public",
                table: "login_failure_counters",
                column: "expires_at_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "login_failure_counters",
                schema: "public");
        }
    }
}

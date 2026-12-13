using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VehicleTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tracking_sessions",
                schema: "logistics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sharing_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    accuracy_m = table.Column<double>(type: "double precision", nullable: true),
                    speed_kmh = table.Column<double>(type: "double precision", nullable: true),
                    heading = table.Column<double>(type: "double precision", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tracking_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_tracking_sessions_shipments_shipment_id",
                        column: x => x.shipment_id,
                        principalSchema: "logistics",
                        principalTable: "shipments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "vehicle_positions",
                schema: "logistics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: false),
                    longitude = table.Column<double>(type: "double precision", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vehicle_positions", x => x.id);
                    table.ForeignKey(
                        name: "fk_vehicle_positions_shipments_shipment_id",
                        column: x => x.shipment_id,
                        principalSchema: "logistics",
                        principalTable: "shipments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_tracking_sessions_shipment_id",
                schema: "logistics",
                table: "tracking_sessions",
                column: "shipment_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tracking_sessions_token_hash",
                schema: "logistics",
                table: "tracking_sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tracking_sessions_workspace_id",
                schema: "logistics",
                table: "tracking_sessions",
                column: "workspace_id");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_positions_recorded_at",
                schema: "logistics",
                table: "vehicle_positions",
                column: "recorded_at");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_positions_shipment_id_recorded_at",
                schema: "logistics",
                table: "vehicle_positions",
                columns: new[] { "shipment_id", "recorded_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tracking_sessions",
                schema: "logistics");

            migrationBuilder.DropTable(
                name: "vehicle_positions",
                schema: "logistics");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Simulation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "simulation");

            migrationBuilder.AddColumn<bool>(
                name: "simulation_running",
                schema: "tenancy",
                table: "workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "simulation_speed",
                schema: "tenancy",
                table: "workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 600);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                schema: "tenancy",
                table: "workspaces",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "returns_at",
                schema: "logistics",
                table: "vehicles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "lost_demand_units",
                schema: "inventory",
                table: "inventory_balances",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "baselines",
                schema: "simulation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    simulation_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    captured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_baselines", x => x.id);
                    table.ForeignKey(
                        name: "fk_baselines_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "events",
                schema: "simulation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    severity = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: true),
                    shipment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_events_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_workspaces_simulation_running",
                schema: "tenancy",
                table: "workspaces",
                column: "simulation_running",
                filter: "simulation_running");

            migrationBuilder.AddCheckConstraint(
                name: "ck_balances_lost_demand",
                schema: "inventory",
                table: "inventory_balances",
                sql: "lost_demand_units >= 0");

            migrationBuilder.CreateIndex(
                name: "ix_baselines_workspace_id",
                schema: "simulation",
                table: "baselines",
                column: "workspace_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_events_workspace_id_occurred_at",
                schema: "simulation",
                table: "events",
                columns: new[] { "workspace_id", "occurred_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "baselines",
                schema: "simulation");

            migrationBuilder.DropTable(
                name: "events",
                schema: "simulation");

            migrationBuilder.DropIndex(
                name: "ix_workspaces_simulation_running",
                schema: "tenancy",
                table: "workspaces");

            migrationBuilder.DropCheckConstraint(
                name: "ck_balances_lost_demand",
                schema: "inventory",
                table: "inventory_balances");

            migrationBuilder.DropColumn(
                name: "simulation_running",
                schema: "tenancy",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "simulation_speed",
                schema: "tenancy",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "xmin",
                schema: "tenancy",
                table: "workspaces");

            migrationBuilder.DropColumn(
                name: "returns_at",
                schema: "logistics",
                table: "vehicles");

            migrationBuilder.DropColumn(
                name: "lost_demand_units",
                schema: "inventory",
                table: "inventory_balances");
        }
    }
}

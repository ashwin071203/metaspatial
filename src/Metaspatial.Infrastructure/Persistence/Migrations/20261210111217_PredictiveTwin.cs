using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PredictiveTwin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "risk_simulations",
                schema: "intelligence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    forecast_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: true),
                    horizon_days = table.Column<int>(type: "integer", nullable: false),
                    trials = table.Column<int>(type: "integer", nullable: false),
                    seed = table.Column<int>(type: "integer", nullable: false),
                    demand_shock_percent = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    supplier_delay_days = table.Column<int>(type: "integer", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    optimization_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    option_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    plan_label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    input_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    positions = table.Column<int>(type: "integer", nullable: false),
                    at_risk = table.Column<int>(type: "integer", nullable: false),
                    at_risk_with_plan = table.Column<int>(type: "integer", nullable: true),
                    expected_lost_units = table.Column<decimal>(type: "numeric(16,1)", precision: 16, scale: 1, nullable: false),
                    expected_lost_units_with_plan = table.Column<decimal>(type: "numeric(16,1)", precision: 16, scale: 1, nullable: true),
                    expected_lost_margin = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    expected_lost_margin_with_plan = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    elapsed_ms = table.Column<int>(type: "integer", nullable: false),
                    method_json = table.Column<string>(type: "jsonb", nullable: false),
                    result_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_risk_simulations", x => x.id);
                    table.CheckConstraint("ck_risk_simulations_horizon", "horizon_days between 1 and 90");
                    table.CheckConstraint("ck_risk_simulations_one_plan", "proposal_id IS NULL OR optimization_run_id IS NULL");
                    table.CheckConstraint("ck_risk_simulations_trials", "trials between 100 and 5000");
                    table.ForeignKey(
                        name: "fk_risk_simulations_forecast_runs_forecast_run_id",
                        column: x => x.forecast_run_id,
                        principalSchema: "intelligence",
                        principalTable: "forecast_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_risk_simulations_optimization_runs_optimization_run_id",
                        column: x => x.optimization_run_id,
                        principalSchema: "intelligence",
                        principalTable: "optimization_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_risk_simulations_proposals_proposal_id",
                        column: x => x.proposal_id,
                        principalSchema: "approvals",
                        principalTable: "proposals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_risk_simulations_warehouses_warehouse_id",
                        column: x => x.warehouse_id,
                        principalSchema: "network",
                        principalTable: "warehouses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_risk_simulations_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_risk_simulations_forecast_run_id",
                schema: "intelligence",
                table: "risk_simulations",
                column: "forecast_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_risk_simulations_optimization_run_id",
                schema: "intelligence",
                table: "risk_simulations",
                column: "optimization_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_risk_simulations_proposal_id",
                schema: "intelligence",
                table: "risk_simulations",
                column: "proposal_id");

            migrationBuilder.CreateIndex(
                name: "ix_risk_simulations_warehouse_id",
                schema: "intelligence",
                table: "risk_simulations",
                column: "warehouse_id");

            migrationBuilder.CreateIndex(
                name: "ix_risk_simulations_workspace_id_created_at",
                schema: "intelligence",
                table: "risk_simulations",
                columns: new[] { "workspace_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_risk_simulations_workspace_id_number",
                schema: "intelligence",
                table: "risk_simulations",
                columns: new[] { "workspace_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "risk_simulations",
                schema: "intelligence");
        }
    }
}

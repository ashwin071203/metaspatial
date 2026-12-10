using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OptimizationEngine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "directive_id",
                schema: "approvals",
                table: "proposals",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "optimization_run_id",
                schema: "approvals",
                table: "proposals",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source",
                schema: "approvals",
                table: "proposals",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Directive");

            migrationBuilder.CreateTable(
                name: "optimization_runs",
                schema: "intelligence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    forecast_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    horizon_days = table.Column<int>(type: "integer", nullable: false),
                    require_full_coverage = table.Column<bool>(type: "boolean", nullable: false),
                    budget = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: true),
                    time_limit_seconds = table.Column<int>(type: "integer", nullable: false),
                    parameters_json = table.Column<string>(type: "jsonb", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    input_json = table.Column<string>(type: "jsonb", nullable: true),
                    input_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    input_summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    solver_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    proven_optimal = table.Column<bool>(type: "boolean", nullable: false),
                    gap = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: true),
                    objective = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    best_bound = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    total_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    baseline_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    expected_savings = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    explanation = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    solver_seconds = table.Column<decimal>(type: "numeric(10,3)", precision: 10, scale: 3, nullable: true),
                    service_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    result_json = table.Column<string>(type: "jsonb", nullable: true),
                    plans_json = table.Column<string>(type: "jsonb", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_optimization_runs", x => x.id);
                    table.CheckConstraint("ck_optimization_runs_horizon", "horizon_days between 1 and 90");
                    table.CheckConstraint("ck_optimization_runs_limit", "time_limit_seconds between 1 and 60");
                    table.CheckConstraint("ck_optimization_runs_proof", "NOT proven_optimal OR solver_status = 'OPTIMAL'");
                    table.ForeignKey(
                        name: "fk_optimization_runs_forecast_runs_forecast_run_id",
                        column: x => x.forecast_run_id,
                        principalSchema: "intelligence",
                        principalTable: "forecast_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_optimization_runs_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_proposals_optimization_run_id",
                schema: "approvals",
                table: "proposals",
                column: "optimization_run_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_proposals_source",
                schema: "approvals",
                table: "proposals",
                sql: "(directive_id IS NOT NULL AND optimization_run_id IS NULL) OR (directive_id IS NULL AND optimization_run_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_optimization_runs_forecast_run_id",
                schema: "intelligence",
                table: "optimization_runs",
                column: "forecast_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_optimization_runs_workspace_id_created_at",
                schema: "intelligence",
                table: "optimization_runs",
                columns: new[] { "workspace_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_optimization_runs_workspace_id_number",
                schema: "intelligence",
                table: "optimization_runs",
                columns: new[] { "workspace_id", "number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_proposals_optimization_runs_optimization_run_id",
                schema: "approvals",
                table: "proposals",
                column: "optimization_run_id",
                principalSchema: "intelligence",
                principalTable: "optimization_runs",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_proposals_optimization_runs_optimization_run_id",
                schema: "approvals",
                table: "proposals");

            migrationBuilder.DropTable(
                name: "optimization_runs",
                schema: "intelligence");

            migrationBuilder.DropIndex(
                name: "ix_proposals_optimization_run_id",
                schema: "approvals",
                table: "proposals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_proposals_source",
                schema: "approvals",
                table: "proposals");

            migrationBuilder.DropColumn(
                name: "optimization_run_id",
                schema: "approvals",
                table: "proposals");

            migrationBuilder.DropColumn(
                name: "source",
                schema: "approvals",
                table: "proposals");

            migrationBuilder.AlterColumn<Guid>(
                name: "directive_id",
                schema: "approvals",
                table: "proposals",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}

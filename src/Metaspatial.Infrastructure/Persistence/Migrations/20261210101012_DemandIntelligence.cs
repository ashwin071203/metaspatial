using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DemandIntelligence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "intelligence");

            migrationBuilder.EnsureSchema(
                name: "governance");

            migrationBuilder.CreateTable(
                name: "forecast_runs",
                schema: "intelligence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    horizon_days = table.Column<int>(type: "integer", nullable: false),
                    interval_level = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: true),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    forced_model = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    first_forecast_day = table.Column<DateOnly>(type: "date", nullable: true),
                    history_from = table.Column<DateOnly>(type: "date", nullable: true),
                    history_to = table.Column<DateOnly>(type: "date", nullable: true),
                    input_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    positions_in_scope = table.Column<int>(type: "integer", nullable: false),
                    positions_forecast = table.Column<int>(type: "integer", nullable: false),
                    positions_skipped = table.Column<int>(type: "integer", nullable: false),
                    model_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    service_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    backtest_test_days = table.Column<int>(type: "integer", nullable: true),
                    backtest_folds = table.Column<int>(type: "integer", nullable: true),
                    backtest_note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    elapsed_ms = table.Column<int>(type: "integer", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    model_notes_json = table.Column<string>(type: "jsonb", nullable: false),
                    skipped_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_forecast_runs", x => x.id);
                    table.CheckConstraint("ck_forecast_runs_horizon", "horizon_days in (7, 14, 30, 90)");
                    table.CheckConstraint("ck_forecast_runs_level", "interval_level between 0.5 and 0.99");
                    table.ForeignKey(
                        name: "fk_forecast_runs_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_forecast_runs_warehouses_warehouse_id",
                        column: x => x.warehouse_id,
                        principalSchema: "network",
                        principalTable: "warehouses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_forecast_runs_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "model_versions",
                schema: "governance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    label = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    first_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_versions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "forecast_series",
                schema: "intelligence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    model_label = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    selection_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    history_days = table.Column<int>(type: "integer", nullable: false),
                    history_units = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    weekly_pattern = table.Column<bool>(type: "boolean", nullable: false),
                    weekly_acf = table.Column<decimal>(type: "numeric(8,4)", precision: 8, scale: 4, nullable: true),
                    interval_note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    unusual_days_json = table.Column<string>(type: "jsonb", nullable: false),
                    available = table.Column<int>(type: "integer", nullable: false),
                    inbound = table.Column<int>(type: "integer", nullable: false),
                    safety_stock = table.Column<int>(type: "integer", nullable: false),
                    forecast_units = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    forecast_upper_units = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    stockout_day = table.Column<int>(type: "integer", nullable: true),
                    stockout_day_high = table.Column<int>(type: "integer", nullable: true),
                    recommended_order_units = table.Column<int>(type: "integer", nullable: false),
                    lead_time_days = table.Column<int>(type: "integer", nullable: false),
                    replenishment_basis = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_forecast_series", x => x.id);
                    table.CheckConstraint("ck_forecast_series_order", "recommended_order_units >= 0");
                    table.ForeignKey(
                        name: "fk_forecast_series_forecast_runs_run_id",
                        column: x => x.run_id,
                        principalSchema: "intelligence",
                        principalTable: "forecast_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_forecast_series_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_forecast_series_warehouses_warehouse_id",
                        column: x => x.warehouse_id,
                        principalSchema: "network",
                        principalTable: "warehouses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "feature_attributions",
                schema: "intelligence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    mean_abs_contribution = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    mean_contribution = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    mean_value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    method = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    base_value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_feature_attributions", x => x.id);
                    table.ForeignKey(
                        name: "fk_feature_attributions_forecast_series_series_id",
                        column: x => x.series_id,
                        principalSchema: "intelligence",
                        principalTable: "forecast_series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "forecast_evaluations",
                schema: "intelligence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    mae = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    rmse = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    wape = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    mase = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    bias = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    points = table.Column<int>(type: "integer", nullable: false),
                    folds = table.Column<int>(type: "integer", nullable: false),
                    sum_abs_error = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    sum_abs_actual = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    selected = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_forecast_evaluations", x => x.id);
                    table.ForeignKey(
                        name: "fk_forecast_evaluations_forecast_series_series_id",
                        column: x => x.series_id,
                        principalSchema: "intelligence",
                        principalTable: "forecast_series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "forecast_points",
                schema: "intelligence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    predicted = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    lower = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    upper = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    actual = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_forecast_points", x => x.id);
                    table.CheckConstraint("ck_forecast_points_nonnegative", "predicted >= 0 and (lower is null or lower >= 0)");
                    table.ForeignKey(
                        name: "fk_forecast_points_forecast_series_series_id",
                        column: x => x.series_id,
                        principalSchema: "intelligence",
                        principalTable: "forecast_series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_feature_attributions_series_id_feature",
                schema: "intelligence",
                table: "feature_attributions",
                columns: new[] { "series_id", "feature" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_forecast_evaluations_series_id_model_key",
                schema: "intelligence",
                table: "forecast_evaluations",
                columns: new[] { "series_id", "model_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_forecast_points_series_id_kind_day",
                schema: "intelligence",
                table: "forecast_points",
                columns: new[] { "series_id", "kind", "day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_forecast_runs_product_id",
                schema: "intelligence",
                table: "forecast_runs",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_forecast_runs_status",
                schema: "intelligence",
                table: "forecast_runs",
                column: "status",
                filter: "status in ('Queued','Running')");

            migrationBuilder.CreateIndex(
                name: "ix_forecast_runs_warehouse_id",
                schema: "intelligence",
                table: "forecast_runs",
                column: "warehouse_id");

            migrationBuilder.CreateIndex(
                name: "ix_forecast_runs_workspace_id_created_at",
                schema: "intelligence",
                table: "forecast_runs",
                columns: new[] { "workspace_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_forecast_runs_workspace_id_number",
                schema: "intelligence",
                table: "forecast_runs",
                columns: new[] { "workspace_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_forecast_series_product_id",
                schema: "intelligence",
                table: "forecast_series",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_forecast_series_run_id_warehouse_id_product_id",
                schema: "intelligence",
                table: "forecast_series",
                columns: new[] { "run_id", "warehouse_id", "product_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_forecast_series_warehouse_id",
                schema: "intelligence",
                table: "forecast_series",
                column: "warehouse_id");

            migrationBuilder.CreateIndex(
                name: "ix_forecast_series_workspace_id_warehouse_id_product_id",
                schema: "intelligence",
                table: "forecast_series",
                columns: new[] { "workspace_id", "warehouse_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_model_versions_key_version",
                schema: "governance",
                table: "model_versions",
                columns: new[] { "key", "version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "feature_attributions",
                schema: "intelligence");

            migrationBuilder.DropTable(
                name: "forecast_evaluations",
                schema: "intelligence");

            migrationBuilder.DropTable(
                name: "forecast_points",
                schema: "intelligence");

            migrationBuilder.DropTable(
                name: "model_versions",
                schema: "governance");

            migrationBuilder.DropTable(
                name: "forecast_series",
                schema: "intelligence");

            migrationBuilder.DropTable(
                name: "forecast_runs",
                schema: "intelligence");
        }
    }
}

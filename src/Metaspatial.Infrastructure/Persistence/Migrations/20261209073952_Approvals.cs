using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Approvals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "approvals");

            migrationBuilder.EnsureSchema(
                name: "procurement");

            migrationBuilder.CreateTable(
                name: "proposals",
                schema: "approvals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    directive_id = table.Column<Guid>(type: "uuid", nullable: false),
                    directive_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    option_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    plan_headline = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    option_json = table.Column<string>(type: "jsonb", nullable: false),
                    alternatives_json = table.Column<string>(type: "jsonb", nullable: false),
                    total_cost = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    net_benefit = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    proposed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposed_by_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    proposed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    planned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    executed_at_simulation_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    execution_json = table.Column<string>(type: "jsonb", nullable: true),
                    outcome = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_proposals", x => x.id);
                    table.CheckConstraint("ck_proposals_cost", "total_cost >= 0");
                    table.ForeignKey(
                        name: "fk_proposals_directives_directive_id",
                        column: x => x.directive_id,
                        principalSchema: "directives",
                        principalTable: "directives",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_proposals_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "proposal_decisions",
                schema: "approvals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    role_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    approval_limit = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_proposal_decisions", x => x.id);
                    table.ForeignKey(
                        name: "fk_proposal_decisions_proposals_proposal_id",
                        column: x => x.proposal_id,
                        principalSchema: "approvals",
                        principalTable: "proposals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "supplier_orders",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    units = table.Column<int>(type: "integer", nullable: false),
                    total_cost = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    ordered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expected_arrival = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_orders", x => x.id);
                    table.CheckConstraint("ck_supplier_orders_units", "units > 0");
                    table.ForeignKey(
                        name: "fk_supplier_orders_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_supplier_orders_proposals_proposal_id",
                        column: x => x.proposal_id,
                        principalSchema: "approvals",
                        principalTable: "proposals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_supplier_orders_warehouses_warehouse_id",
                        column: x => x.warehouse_id,
                        principalSchema: "network",
                        principalTable: "warehouses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_proposal_decisions_proposal_id",
                schema: "approvals",
                table: "proposal_decisions",
                column: "proposal_id");

            migrationBuilder.CreateIndex(
                name: "ix_proposals_directive_id",
                schema: "approvals",
                table: "proposals",
                column: "directive_id");

            migrationBuilder.CreateIndex(
                name: "ix_proposals_workspace_id_number",
                schema: "approvals",
                table: "proposals",
                columns: new[] { "workspace_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_proposals_workspace_id_status",
                schema: "approvals",
                table: "proposals",
                columns: new[] { "workspace_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_product_id",
                schema: "procurement",
                table: "supplier_orders",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_proposal_id",
                schema: "procurement",
                table: "supplier_orders",
                column: "proposal_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_warehouse_id",
                schema: "procurement",
                table: "supplier_orders",
                column: "warehouse_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_workspace_id_number",
                schema: "procurement",
                table: "supplier_orders",
                columns: new[] { "workspace_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_workspace_id_status",
                schema: "procurement",
                table: "supplier_orders",
                columns: new[] { "workspace_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "proposal_decisions",
                schema: "approvals");

            migrationBuilder.DropTable(
                name: "supplier_orders",
                schema: "procurement");

            migrationBuilder.DropTable(
                name: "proposals",
                schema: "approvals");
        }
    }
}

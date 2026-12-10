using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Operations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "freight_cost",
                schema: "procurement",
                table: "supplier_orders",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "goods_cost",
                schema: "procurement",
                table: "supplier_orders",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "promised_arrival",
                schema: "procurement",
                table: "supplier_orders",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<Guid>(
                name: "rfq_id",
                schema: "procurement",
                table: "supplier_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "supplier_id",
                schema: "procurement",
                table: "supplier_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "unit_price",
                schema: "procurement",
                table: "supplier_orders",
                type: "numeric(14,2)",
                precision: 14,
                scale: 2,
                nullable: true);

            // Orders placed before this migration were spot purchases: all goods, promised when they were expected.
            migrationBuilder.Sql("UPDATE procurement.supplier_orders SET goods_cost = total_cost, promised_arrival = expected_arrival;");

            migrationBuilder.CreateTable(
                name: "rfqs",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    units = table.Column<int>(type: "integer", nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    needed_by = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    awarded_quote_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purchase_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    awarded_by_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    awarded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rfqs", x => x.id);
                    table.CheckConstraint("ck_rfqs_units", "units > 0");
                    table.ForeignKey(
                        name: "fk_rfqs_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rfqs_warehouses_warehouse_id",
                        column: x => x.warehouse_id,
                        principalSchema: "network",
                        principalTable: "warehouses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rfqs_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "suppliers",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    city = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    latitude = table.Column<double>(type: "double precision", nullable: false),
                    longitude = table.Column<double>(type: "double precision", nullable: false),
                    categories = table.Column<string[]>(type: "text[]", nullable: false),
                    lead_time_days = table.Column<int>(type: "integer", nullable: false),
                    price_index = table.Column<decimal>(type: "numeric(6,4)", precision: 6, scale: 4, nullable: false),
                    reliability = table.Column<decimal>(type: "numeric(5,4)", precision: 5, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_suppliers", x => x.id);
                    table.CheckConstraint("ck_suppliers_lead", "lead_time_days between 1 and 60");
                    table.CheckConstraint("ck_suppliers_reliability", "reliability between 0 and 1");
                    table.ForeignKey(
                        name: "fk_suppliers_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "rfq_quotes",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    rfq_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    freight = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    lead_time_hours = table.Column<int>(type: "integer", nullable: false),
                    recommended = table.Column<bool>(type: "boolean", nullable: false),
                    risk_adjusted_cost = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rfq_quotes", x => x.id);
                    table.ForeignKey(
                        name: "fk_rfq_quotes_rfqs_rfq_id",
                        column: x => x.rfq_id,
                        principalSchema: "procurement",
                        principalTable: "rfqs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_rfq_quotes_suppliers_supplier_id",
                        column: x => x.supplier_id,
                        principalSchema: "procurement",
                        principalTable: "suppliers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_rfq_id",
                schema: "procurement",
                table: "supplier_orders",
                column: "rfq_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_supplier_id",
                schema: "procurement",
                table: "supplier_orders",
                column: "supplier_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_orders_workspace_id_supplier_id",
                schema: "procurement",
                table: "supplier_orders",
                columns: new[] { "workspace_id", "supplier_id" });

            migrationBuilder.CreateIndex(
                name: "ix_rfq_quotes_rfq_id_supplier_id",
                schema: "procurement",
                table: "rfq_quotes",
                columns: new[] { "rfq_id", "supplier_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_rfq_quotes_supplier_id",
                schema: "procurement",
                table: "rfq_quotes",
                column: "supplier_id");

            migrationBuilder.CreateIndex(
                name: "ix_rfqs_product_id",
                schema: "procurement",
                table: "rfqs",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_rfqs_warehouse_id",
                schema: "procurement",
                table: "rfqs",
                column: "warehouse_id");

            migrationBuilder.CreateIndex(
                name: "ix_rfqs_workspace_id_number",
                schema: "procurement",
                table: "rfqs",
                columns: new[] { "workspace_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_rfqs_workspace_id_status",
                schema: "procurement",
                table: "rfqs",
                columns: new[] { "workspace_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_suppliers_workspace_id_code",
                schema: "procurement",
                table: "suppliers",
                columns: new[] { "workspace_id", "code" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_supplier_orders_rfqs_rfq_id",
                schema: "procurement",
                table: "supplier_orders",
                column: "rfq_id",
                principalSchema: "procurement",
                principalTable: "rfqs",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_supplier_orders_suppliers_supplier_id",
                schema: "procurement",
                table: "supplier_orders",
                column: "supplier_id",
                principalSchema: "procurement",
                principalTable: "suppliers",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_supplier_orders_rfqs_rfq_id",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropForeignKey(
                name: "fk_supplier_orders_suppliers_supplier_id",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropTable(
                name: "rfq_quotes",
                schema: "procurement");

            migrationBuilder.DropTable(
                name: "rfqs",
                schema: "procurement");

            migrationBuilder.DropTable(
                name: "suppliers",
                schema: "procurement");

            migrationBuilder.DropIndex(
                name: "ix_supplier_orders_rfq_id",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropIndex(
                name: "ix_supplier_orders_supplier_id",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropIndex(
                name: "ix_supplier_orders_workspace_id_supplier_id",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropColumn(
                name: "freight_cost",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropColumn(
                name: "goods_cost",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropColumn(
                name: "promised_arrival",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropColumn(
                name: "rfq_id",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropColumn(
                name: "supplier_id",
                schema: "procurement",
                table: "supplier_orders");

            migrationBuilder.DropColumn(
                name: "unit_price",
                schema: "procurement",
                table: "supplier_orders");
        }
    }
}

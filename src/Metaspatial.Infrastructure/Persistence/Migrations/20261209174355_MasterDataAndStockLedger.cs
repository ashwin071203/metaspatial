using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Metaspatial.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MasterDataAndStockLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<double>(
                name: "longitude",
                schema: "procurement",
                table: "suppliers",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(double),
                oldType: "double precision");

            migrationBuilder.AlterColumn<double>(
                name: "latitude",
                schema: "procurement",
                table: "suppliers",
                type: "double precision",
                nullable: true,
                oldClrType: typeof(double),
                oldType: "double precision");

            migrationBuilder.AlterColumn<string>(
                name: "category",
                schema: "simulation",
                table: "disruptions",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(24)",
                oldMaxLength: 24,
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "categories",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_categories", x => x.id);
                    table.ForeignKey(
                        name: "fk_categories_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stock_movements",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    delta = table.Column<int>(type: "integer", nullable: false),
                    balance_after = table.Column<int>(type: "integer", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    source_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_movements", x => x.id);
                    table.CheckConstraint("ck_movements_quantity", "quantity >= 0 AND balance_after >= 0");
                    table.ForeignKey(
                        name: "fk_stock_movements_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_movements_warehouses_warehouse_id",
                        column: x => x.warehouse_id,
                        principalSchema: "network",
                        principalTable: "warehouses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_movements_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "tenancy",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_categories_workspace_id_name",
                schema: "inventory",
                table: "categories",
                columns: new[] { "workspace_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_product_id",
                schema: "inventory",
                table: "stock_movements",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_warehouse_id_product_id_occurred_at",
                schema: "inventory",
                table: "stock_movements",
                columns: new[] { "warehouse_id", "product_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_workspace_id_occurred_at",
                schema: "inventory",
                table: "stock_movements",
                columns: new[] { "workspace_id", "occurred_at" });

            // Existing workspaces: their categories are the names already in use on products, zones and supplier ranges.
            migrationBuilder.Sql("""
                INSERT INTO inventory.categories (id, workspace_id, name)
                SELECT gen_random_uuid(), x.workspace_id, x.name FROM (
                    SELECT workspace_id, category AS name FROM inventory.products
                    UNION SELECT w.workspace_id, z.category FROM network.warehouse_zones z JOIN network.warehouses w ON w.id = z.warehouse_id
                    UNION SELECT s.workspace_id, unnest(s.categories) FROM procurement.suppliers s
                ) x
                WHERE x.name IS NOT NULL AND x.name <> ''
                ON CONFLICT DO NOTHING;
                """);

            // New permissions, granted once to existing system roles as the role templates now do. Roles an administrator
            // edits later keep their edits: this runs only when the database is upgraded.
            migrationBuilder.Sql("""
                INSERT INTO access.permissions (key, module, description) VALUES
                    ('inventory.record', 'Inventory', 'Record receipts, sales, transfers, adjustments and stock counts; import stock and sales'),
                    ('masterdata.manage', 'Master data', 'Maintain categories, sites, lanes, fleet, products, suppliers and stock policies; import them from CSV')
                ON CONFLICT DO NOTHING;
                INSERT INTO access.role_permissions (role_id, permission_key)
                SELECT r.id, g.permission_key FROM access.roles r
                JOIN (VALUES
                    ('planner', 'inventory.record'), ('planner', 'masterdata.manage'),
                    ('procurement', 'inventory.record'), ('logistics', 'inventory.record'),
                    ('director', 'inventory.record'), ('director', 'masterdata.manage'),
                    ('admin', 'masterdata.manage'), ('admin', 'inventory.read'), ('admin', 'logistics.read'), ('admin', 'procurement.read')
                ) AS g(role_key, permission_key) ON g.role_key = r.key
                WHERE r.is_system
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "categories",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "stock_movements",
                schema: "inventory");

            migrationBuilder.AlterColumn<double>(
                name: "longitude",
                schema: "procurement",
                table: "suppliers",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0,
                oldClrType: typeof(double),
                oldType: "double precision",
                oldNullable: true);

            migrationBuilder.AlterColumn<double>(
                name: "latitude",
                schema: "procurement",
                table: "suppliers",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0,
                oldClrType: typeof(double),
                oldType: "double precision",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "category",
                schema: "simulation",
                table: "disruptions",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldNullable: true);
        }
    }
}

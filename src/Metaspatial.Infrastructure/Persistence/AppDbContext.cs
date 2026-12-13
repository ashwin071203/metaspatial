using System.Linq.Expressions;
using Metaspatial.Application.Abstractions;
using Metaspatial.Application.Access;
using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
using Metaspatial.Domain.Common;
using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;
using Metaspatial.Domain.Network;
using Metaspatial.Domain.Directives;
using Metaspatial.Domain.Governance;
using Metaspatial.Domain.Intelligence;
using Metaspatial.Domain.Knowledge;
using Metaspatial.Domain.Procurement;
using Metaspatial.Domain.Proposals;
using Metaspatial.Domain.Simulation;
using Metaspatial.Domain.Tenancy;
using Metaspatial.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenant)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options), IAppDbContext
{
    /// <summary>Referenced by global query filters; EF re-evaluates it per query. Guid.Empty matches nothing.</summary>
    private Guid CurrentWorkspaceId => tenant.WorkspaceId ?? Guid.Empty;

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<PermissionRecord> PermissionRecords => Set<PermissionRecord>();
    public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();
    public DbSet<UserInvitation> UserInvitations => Set<UserInvitation>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<WarehouseZone> WarehouseZones => Set<WarehouseZone>();
    public DbSet<TransportLane> TransportLanes => Set<TransportLane>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<InventoryBalance> InventoryBalances => Set<InventoryBalance>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<ShipmentLine> ShipmentLines => Set<ShipmentLine>();
    public DbSet<TrackingSession> TrackingSessions => Set<TrackingSession>();
    public DbSet<VehiclePosition> VehiclePositions => Set<VehiclePosition>();
    public DbSet<SimulationEvent> SimulationEvents => Set<SimulationEvent>();
    public DbSet<SimulationBaseline> SimulationBaselines => Set<SimulationBaseline>();
    public DbSet<Directive> Directives => Set<Directive>();
    public DbSet<AgentTask> AgentTasks => Set<AgentTask>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<ProposalDecision> ProposalDecisions => Set<ProposalDecision>();
    public DbSet<SupplierOrder> SupplierOrders => Set<SupplierOrder>();
    public DbSet<Disruption> Disruptions => Set<Disruption>();
    public DbSet<SimulationCheckpoint> SimulationCheckpoints => Set<SimulationCheckpoint>();
    public DbSet<Scenario> Scenarios => Set<Scenario>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Rfq> Rfqs => Set<Rfq>();
    public DbSet<RfqQuote> RfqQuotes => Set<RfqQuote>();
    public DbSet<ModelVersion> ModelVersions => Set<ModelVersion>();
    public DbSet<ForecastRun> ForecastRuns => Set<ForecastRun>();
    public DbSet<ForecastSeries> ForecastSeries => Set<ForecastSeries>();
    public DbSet<OptimizationRun> OptimizationRuns => Set<OptimizationRun>();
    public DbSet<RiskSimulation> RiskSimulations => Set<RiskSimulation>();
    public DbSet<KnowledgeDocument> KnowledgeDocuments => Set<KnowledgeDocument>();
    public DbSet<KnowledgeChunk> KnowledgeChunks => Set<KnowledgeChunk>();
    public DbSet<KnowledgeQuery> KnowledgeQueries => Set<KnowledgeQuery>();

    // Identity already exposes "Roles"; the domain role set is exposed through the interface only.
    DbSet<Role> IAppDbContext.Roles => Set<Role>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        // Identity tables live in their own schema.
        b.Entity<AppUser>(e => { e.ToTable("users", "identity"); e.Property(u => u.DisplayName).HasMaxLength(120).IsRequired(); });
        b.Entity<IdentityRole<Guid>>().ToTable("identity_roles", "identity");
        b.Entity<IdentityUserRole<Guid>>().ToTable("user_roles", "identity");
        b.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims", "identity");
        b.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins", "identity");
        b.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens", "identity");
        b.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims", "identity");

        b.Entity<Organization>(e =>
        {
            e.ToTable("organizations", "tenancy");
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Slug).HasMaxLength(80).IsRequired();
            e.HasIndex(x => x.Slug).IsUnique();
            e.HasMany(x => x.Workspaces).WithOne(w => w.Organization).HasForeignKey(w => w.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Workspace>(e =>
        {
            e.ToTable("workspaces", "tenancy");
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.Slug).HasMaxLength(80).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
            e.HasIndex(x => new { x.OrganizationId, x.Slug }).IsUnique();
            e.Property<uint>("xmin").IsRowVersion();
            e.HasIndex(x => x.SimulationRunning).HasFilter("simulation_running");
            e.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
        });

        b.Entity<PermissionRecord>(e =>
        {
            e.ToTable("permissions", "access");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Module).HasMaxLength(64).IsRequired();
            e.Property(x => x.Description).HasMaxLength(256).IsRequired();
        });
        b.Entity<Role>(e =>
        {
            e.ToTable("roles", "access");
            e.Property(x => x.Key).HasMaxLength(64).IsRequired();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(400);
            e.Property(x => x.ApprovalLimit).HasPrecision(18, 2);
            e.HasIndex(x => new { x.OrganizationId, x.Key }).IsUnique();
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<RolePermission>(e =>
        {
            e.ToTable("role_permissions", "access");
            e.HasKey(x => new { x.RoleId, x.PermissionKey });
            e.HasOne<PermissionRecord>().WithMany().HasForeignKey(x => x.PermissionKey).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<WorkspaceMember>(e =>
        {
            e.ToTable("workspace_members", "access");
            e.HasIndex(x => new { x.WorkspaceId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<UserInvitation>(e =>
        {
            e.ToTable("invitations", "access");
            e.Property(x => x.Email).HasMaxLength(256).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(120).IsRequired();
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Email });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events", "audit");
            e.Property(x => x.ActorName).HasMaxLength(160).IsRequired();
            e.Property(x => x.Action).HasMaxLength(96).IsRequired();
            e.Property(x => x.ResourceType).HasMaxLength(64).IsRequired();
            e.Property(x => x.ResourceId).HasMaxLength(64);
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Before).HasColumnType("jsonb");
            e.Property(x => x.After).HasColumnType("jsonb");
            e.Property(x => x.Detail).HasMaxLength(1000);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasIndex(x => new { x.WorkspaceId, x.OccurredAt });
            e.HasIndex(x => new { x.OrganizationId, x.OccurredAt });
        });

        b.Entity<Warehouse>(e =>
        {
            e.ToTable("warehouses", "network");
            e.Property(x => x.Code).HasMaxLength(16).IsRequired();
            e.Property(x => x.Name).HasMaxLength(160).IsRequired();
            e.Property(x => x.City).HasMaxLength(80).IsRequired();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.CapacityM3).HasPrecision(14, 2);
            e.HasIndex(x => new { x.WorkspaceId, x.Code }).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Zones).WithOne().HasForeignKey(z => z.WarehouseId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("ck_warehouses_capacity", "capacity_m3 > 0"));
        });
        b.Entity<WarehouseZone>(e =>
        {
            e.ToTable("warehouse_zones", "network");
            e.Property(x => x.Code).HasMaxLength(16).IsRequired();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Category).HasMaxLength(32);
            e.Property(x => x.CapacityM3).HasPrecision(14, 2);
            e.HasIndex(x => new { x.WarehouseId, x.Code }).IsUnique();
        });
        b.Entity<TransportLane>(e =>
        {
            e.ToTable("transport_lanes", "network");
            e.Property(x => x.Corridor).HasMaxLength(80).IsRequired();
            e.Property(x => x.DistanceKm).HasPrecision(10, 1);
            e.Property(x => x.TransitHours).HasPrecision(8, 2);
            e.Property(x => x.TollPerTrip).HasPrecision(12, 2);
            e.HasIndex(x => new { x.WorkspaceId, x.OriginWarehouseId, x.DestinationWarehouseId }).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.OriginWarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.DestinationWarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("ck_lanes_distinct", "origin_warehouse_id <> destination_warehouse_id"));
        });

        b.Entity<StockMovement>(e =>
        {
            e.ToTable("stock_movements", "inventory");
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Reference).HasMaxLength(StockMovement.MaxReferenceLength);
            e.Property(x => x.Note).HasMaxLength(StockMovement.MaxNoteLength);
            e.Property(x => x.RecordedByName).HasMaxLength(160).IsRequired();
            e.Property(x => x.SourceType).HasMaxLength(32);
            e.HasIndex(x => new { x.WorkspaceId, x.OccurredAt });
            e.HasIndex(x => new { x.WarehouseId, x.ProductId, x.OccurredAt });
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("ck_movements_quantity", "quantity >= 0 AND balance_after >= 0"));
        });
        b.Entity<Category>(e =>
        {
            e.ToTable("categories", "inventory");
            e.Property(x => x.Name).HasMaxLength(Category.MaxNameLength).IsRequired();
            e.Property(x => x.Description).HasMaxLength(Category.MaxDescriptionLength);
            e.HasIndex(x => new { x.WorkspaceId, x.Name }).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Product>(e =>
        {
            e.ToTable("products", "inventory");
            e.Property(x => x.Sku).HasMaxLength(32).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Category).HasMaxLength(32);
            e.Property(x => x.UnitCost).HasPrecision(14, 2);
            e.Property(x => x.UnitPrice).HasPrecision(14, 2);
            e.Property(x => x.UnitVolumeM3).HasPrecision(10, 5);
            e.Property(x => x.UnitWeightKg).HasPrecision(10, 3);
            e.HasIndex(x => new { x.WorkspaceId, x.Sku }).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<InventoryBalance>(e =>
        {
            e.ToTable("inventory_balances", "inventory");
            e.Property(x => x.AverageDailyDemand).HasPrecision(12, 3);
            e.HasIndex(x => new { x.WarehouseId, x.ProductId }).IsUnique();
            e.HasIndex(x => x.WorkspaceId);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
            e.Property<uint>("xmin").IsRowVersion();
            e.Ignore(x => x.Available);
            e.Ignore(x => x.Status);
            e.Ignore(x => x.DaysOfCover);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_balances_on_hand", "on_hand >= 0");
                t.HasCheckConstraint("ck_balances_reserved", "reserved >= 0 AND reserved <= on_hand");
                t.HasCheckConstraint("ck_balances_policy", "reorder_point >= safety_stock AND safety_stock >= 0");
                t.HasCheckConstraint("ck_balances_lost_demand", "lost_demand_units >= 0");
            });
        });

        b.Entity<Vehicle>(e =>
        {
            e.ToTable("vehicles", "logistics");
            e.Property(x => x.Registration).HasMaxLength(20).IsRequired();
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.CapacityM3).HasPrecision(8, 2);
            e.Property(x => x.CapacityKg).HasPrecision(10, 1);
            e.Property(x => x.CostPerKm).HasPrecision(8, 2);
            e.HasIndex(x => new { x.WorkspaceId, x.Registration }).IsUnique();
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.HomeWarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.CurrentWarehouseId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<Shipment>(e =>
        {
            e.ToTable("shipments", "logistics");
            e.Property(x => x.Number).HasMaxLength(24).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Status });
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.OriginWarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.DestinationWarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<TransportLane>().WithMany().HasForeignKey(x => x.LaneId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Vehicle>().WithMany().HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.ShipmentId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("ck_shipments_eta", "eta > planned_departure"));
        });
        b.Entity<ShipmentLine>(e =>
        {
            e.ToTable("shipment_lines", "logistics");
            e.HasKey(x => new { x.ShipmentId, x.ProductId });
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("ck_shipment_lines_qty", "quantity > 0"));
        });
        b.Entity<TrackingSession>(e =>
        {
            e.ToTable("tracking_sessions", "logistics");
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.ShipmentId).IsUnique();
            e.HasIndex(x => x.WorkspaceId);
            e.HasOne<Shipment>().WithOne().HasForeignKey<TrackingSession>(x => x.ShipmentId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<VehiclePosition>(e =>
        {
            e.ToTable("vehicle_positions", "logistics");
            e.HasIndex(x => new { x.ShipmentId, x.RecordedAt });
            e.HasIndex(x => x.RecordedAt);
            e.HasOne<Shipment>().WithMany().HasForeignKey(x => x.ShipmentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SimulationEvent>(e =>
        {
            e.ToTable("events", "simulation");
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Detail).HasMaxLength(500);
            e.HasIndex(x => new { x.WorkspaceId, x.OccurredAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<SimulationBaseline>(e =>
        {
            e.ToTable("baselines", "simulation");
            e.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => x.WorkspaceId).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Disruption>(e =>
        {
            e.ToTable("disruptions", "simulation");
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(24);
            e.Property(x => x.Category).HasMaxLength(32);
            e.Property(x => x.Percent).HasPrecision(6, 2);
            e.Property(x => x.Label).HasMaxLength(Disruption.MaxLabelLength).IsRequired();
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.CreatedByName).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.WorkspaceId, x.EndsAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<TransportLane>().WithMany().HasForeignKey(x => x.LaneId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Scenario>().WithMany().HasForeignKey(x => x.ScenarioId).OnDelete(DeleteBehavior.SetNull);
            e.ToTable(t => t.HasCheckConstraint("ck_disruptions_window", "ends_at >= starts_at"));
        });
        b.Entity<SimulationCheckpoint>(e =>
        {
            e.ToTable("checkpoints", "simulation");
            e.Property(x => x.Name).HasMaxLength(SimulationCheckpoint.MaxNameLength).IsRequired();
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.CreatedByName).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.WorkspaceId, x.CreatedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<Scenario>(e =>
        {
            e.ToTable("scenarios", "simulation");
            e.Property(x => x.Number).HasMaxLength(24).IsRequired();
            e.Property(x => x.Name).HasMaxLength(Scenario.MaxNameLength).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.StartLabel).HasMaxLength(120).IsRequired();
            e.Property(x => x.DisruptionsJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.ResultJson).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.LostMarginDelta).HasPrecision(16, 2);
            e.Property(x => x.CreatedByName).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.CreatedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SimulationCheckpoint>().WithMany().HasForeignKey(x => x.CheckpointId).OnDelete(DeleteBehavior.SetNull);
            e.ToTable(t => t.HasCheckConstraint("ck_scenarios_horizon", "horizon_days between 1 and 14"));
        });

        b.Entity<Directive>(e =>
        {
            e.ToTable("directives", "directives");
            e.Property(x => x.Number).HasMaxLength(16).IsRequired();
            e.Property(x => x.Text).HasMaxLength(Directive.MaxTextLength).IsRequired();
            e.Property(x => x.InterpretationJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.PlanJson).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.SubmittedByName).HasMaxLength(120).IsRequired();
            e.Property(x => x.Summary).HasMaxLength(500);
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.SubmittedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Tasks).WithOne().HasForeignKey(t => t.DirectiveId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<AgentTask>(e =>
        {
            e.ToTable("agent_tasks", "directives");
            e.Property(x => x.Key).HasMaxLength(32).IsRequired();
            e.Property(x => x.Title).HasMaxLength(120).IsRequired();
            e.Property(x => x.Agent).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.DependsOn).IsRequired();
            e.Property(x => x.Summary).HasMaxLength(500);
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.OutputJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.DirectiveId, x.Key }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_agent_tasks_attempts", "attempts >= 0 and attempts <= max_attempts"));
        });

        b.Entity<Proposal>(e =>
        {
            e.ToTable("proposals", "approvals");
            e.Property<uint>("xmin").IsRowVersion(); // two approvers deciding at once: the second gets 409
            e.Property(x => x.Number).HasMaxLength(16).IsRequired();
            e.Property(x => x.DirectiveNumber).HasMaxLength(16).IsRequired();
            e.Property(x => x.OptionKey).HasMaxLength(32).IsRequired();
            e.Property(x => x.Title).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1000).IsRequired();
            e.Property(x => x.PlanHeadline).HasMaxLength(500).IsRequired();
            e.Property(x => x.OptionJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.AlternativesJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.ExecutionJson).HasColumnType("jsonb");
            e.Property(x => x.TotalCost).HasPrecision(14, 2);
            e.Property(x => x.NetBenefit).HasPrecision(14, 2);
            e.Property(x => x.Note).HasMaxLength(Proposal.MaxNoteLength);
            e.Property(x => x.ProposedByName).HasMaxLength(120).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Outcome).HasMaxLength(500);
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Status });
            e.HasIndex(x => x.DirectiveId);
            e.HasIndex(x => x.OptimizationRunId);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ProposalSource.Directive).HasSentinel((ProposalSource)(-1));
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Directive>().WithMany().HasForeignKey(x => x.DirectiveId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OptimizationRun>().WithMany().HasForeignKey(x => x.OptimizationRunId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.SourceId);
            e.HasMany(x => x.Decisions).WithOne().HasForeignKey(d => d.ProposalId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_proposals_cost", "total_cost >= 0");
                // Exactly one source: a directive or an optimisation run.
                t.HasCheckConstraint("ck_proposals_source", "(directive_id IS NOT NULL AND optimization_run_id IS NULL) OR (directive_id IS NULL AND optimization_run_id IS NOT NULL)");
            });
        });
        b.Entity<ProposalDecision>(e =>
        {
            e.ToTable("proposal_decisions", "approvals");
            // Ids are assigned in the domain; without this a decision added to a tracked proposal is treated as an existing row.
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.RoleName).HasMaxLength(120).IsRequired();
            e.Property(x => x.ApprovalLimit).HasPrecision(14, 2);
            e.Property(x => x.Decision).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Comment).HasMaxLength(Proposal.MaxNoteLength);
            e.HasIndex(x => x.ProposalId);
        });
        b.Entity<Supplier>(e =>
        {
            e.ToTable("suppliers", "procurement");
            e.Property(x => x.Code).HasMaxLength(16).IsRequired();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.City).HasMaxLength(80).IsRequired();
            e.PrimitiveCollection(x => x.Categories);
            e.Property(x => x.PriceIndex).HasPrecision(6, 4);
            e.Property(x => x.Reliability).HasPrecision(5, 4);
            e.HasIndex(x => new { x.WorkspaceId, x.Code }).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_suppliers_reliability", "reliability between 0 and 1");
                t.HasCheckConstraint("ck_suppliers_lead", "lead_time_days between 1 and 60");
            });
        });
        b.Entity<Rfq>(e =>
        {
            e.ToTable("rfqs", "procurement");
            e.Property(x => x.Number).HasMaxLength(24).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Note).HasMaxLength(Rfq.MaxNoteLength);
            e.Property(x => x.CreatedByName).HasMaxLength(120).IsRequired();
            e.Property(x => x.AwardedByName).HasMaxLength(120);
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Status });
            e.HasMany(x => x.Quotes).WithOne().HasForeignKey(q => q.RfqId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Quotes).AutoInclude();
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t => t.HasCheckConstraint("ck_rfqs_units", "units > 0"));
        });
        b.Entity<RfqQuote>(e =>
        {
            e.ToTable("rfq_quotes", "procurement");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.UnitPrice).HasPrecision(14, 2);
            e.Property(x => x.Freight).HasPrecision(14, 2);
            e.Property(x => x.RiskAdjustedCost).HasPrecision(16, 2);
            e.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.RfqId, x.SupplierId }).IsUnique();
        });

        b.Entity<SupplierOrder>(e =>
        {
            e.ToTable("supplier_orders", "procurement");
            e.Property(x => x.Number).HasMaxLength(24).IsRequired();
            e.Property(x => x.TotalCost).HasPrecision(14, 2);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Status });
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Proposal>().WithMany().HasForeignKey(x => x.ProposalId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.GoodsCost).HasPrecision(14, 2);
            e.Property(x => x.FreightCost).HasPrecision(14, 2);
            e.Property(x => x.UnitPrice).HasPrecision(14, 2);
            e.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Rfq>().WithMany().HasForeignKey(x => x.RfqId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.WorkspaceId, x.SupplierId });
            e.ToTable(t => t.HasCheckConstraint("ck_supplier_orders_units", "units > 0"));
        });

        ConfigureIntelligence(b);
        ApplyTenantFilters(b);
    }

    private static void ConfigureIntelligence(ModelBuilder b)
    {
        b.Entity<ModelVersion>(e =>
        {
            e.ToTable("model_versions", "governance");
            e.Property(x => x.Key).HasMaxLength(64).IsRequired();
            e.Property(x => x.Version).HasMaxLength(32).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(32).IsRequired();
            e.Property(x => x.Label).HasMaxLength(120).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1000).IsRequired();
            e.HasIndex(x => new { x.Key, x.Version }).IsUnique();
        });
        b.Entity<ForecastRun>(e =>
        {
            e.ToTable("forecast_runs", "intelligence");
            e.Property(x => x.Number).HasMaxLength(16).IsRequired();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.IntervalLevel).HasPrecision(4, 3);
            e.Property(x => x.Category).HasMaxLength(32);
            e.Property(x => x.ForcedModel).HasMaxLength(32);
            e.Property(x => x.RequestedByName).HasMaxLength(120).IsRequired();
            e.Property(x => x.InputFingerprint).HasMaxLength(64);
            e.Property(x => x.ModelVersion).HasMaxLength(32);
            e.Property(x => x.ServiceVersion).HasMaxLength(32);
            e.Property(x => x.BacktestNote).HasMaxLength(300);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.Property(x => x.ModelNotesJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.SkippedJson).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.CreatedAt });
            e.HasIndex(x => x.Status).HasFilter("status in ('Queued','Running')");
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Series).WithOne().HasForeignKey(s => s.RunId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_forecast_runs_horizon", "horizon_days in (7, 14, 30, 90)");
                t.HasCheckConstraint("ck_forecast_runs_level", "interval_level between 0.5 and 0.99");
            });
        });
        b.Entity<OptimizationRun>(e =>
        {
            e.ToTable("optimization_runs", "intelligence");
            e.Property(x => x.Number).HasMaxLength(16).IsRequired();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(x => x.Budget).HasPrecision(16, 2);
            e.Property(x => x.ParametersJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.RequestedByName).HasMaxLength(120).IsRequired();
            e.Property(x => x.InputJson).HasColumnType("jsonb");
            e.Property(x => x.InputFingerprint).HasMaxLength(64);
            e.Property(x => x.InputSummary).HasMaxLength(1000);
            e.Property(x => x.SolverStatus).HasMaxLength(24);
            e.Property(x => x.Gap).HasPrecision(12, 6);
            e.Property(x => x.Objective).HasPrecision(18, 2);
            e.Property(x => x.BestBound).HasPrecision(18, 2);
            e.Property(x => x.TotalCost).HasPrecision(18, 2);
            e.Property(x => x.BaselineCost).HasPrecision(18, 2);
            e.Property(x => x.ExpectedSavings).HasPrecision(18, 2);
            e.Property(x => x.SolverSeconds).HasPrecision(10, 3);
            e.Property(x => x.Explanation).HasMaxLength(2000);
            e.Property(x => x.ServiceVersion).HasMaxLength(32);
            e.Property(x => x.ResultJson).HasColumnType("jsonb");
            e.Property(x => x.PlansJson).HasColumnType("jsonb");
            e.Property(x => x.Error).HasMaxLength(1000);
            e.Ignore(x => x.Feasible);
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.CreatedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ForecastRun>().WithMany().HasForeignKey(x => x.ForecastRunId).OnDelete(DeleteBehavior.Restrict);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_optimization_runs_horizon", "horizon_days between 1 and 90");
                t.HasCheckConstraint("ck_optimization_runs_limit", "time_limit_seconds between 1 and 60");
                // "Optimal" is only ever what the solver proved.
                t.HasCheckConstraint("ck_optimization_runs_proof", "NOT proven_optimal OR solver_status = 'OPTIMAL'");
            });
        });
        b.Entity<RiskSimulation>(e =>
        {
            e.ToTable("risk_simulations", "intelligence");
            e.Property(x => x.Number).HasMaxLength(16).IsRequired();
            e.Property(x => x.DemandShockPercent).HasPrecision(6, 2);
            e.Property(x => x.OptionKey).HasMaxLength(32);
            e.Property(x => x.PlanLabel).HasMaxLength(200);
            e.Property(x => x.RequestedByName).HasMaxLength(120).IsRequired();
            e.Property(x => x.InputFingerprint).HasMaxLength(64);
            e.Property(x => x.ExpectedLostUnits).HasPrecision(16, 1);
            e.Property(x => x.ExpectedLostUnitsWithPlan).HasPrecision(16, 1);
            e.Property(x => x.ExpectedLostMargin).HasPrecision(18, 2);
            e.Property(x => x.ExpectedLostMarginWithPlan).HasPrecision(18, 2);
            e.Property(x => x.MethodJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.ResultJson).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.CreatedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ForecastRun>().WithMany().HasForeignKey(x => x.ForecastRunId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Proposal>().WithMany().HasForeignKey(x => x.ProposalId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<OptimizationRun>().WithMany().HasForeignKey(x => x.OptimizationRunId).OnDelete(DeleteBehavior.SetNull);
            e.ToTable(t =>
            {
                t.HasCheckConstraint("ck_risk_simulations_trials", "trials between 100 and 5000");
                t.HasCheckConstraint("ck_risk_simulations_horizon", "horizon_days between 1 and 90");
                t.HasCheckConstraint("ck_risk_simulations_one_plan", "proposal_id IS NULL OR optimization_run_id IS NULL");
            });
        });
        // Knowledge base. Chunk embeddings are real[] so the schema works with or without pgvector; the full-text column
        // (search_vector, a generated tsvector with a GIN index) is created by the migration and used only by raw SQL.
        b.Entity<KnowledgeDocument>(e =>
        {
            e.ToTable("documents", "knowledge");
            e.Property(x => x.Number).HasMaxLength(16).IsRequired();
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(255).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(16).IsRequired();
            e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            e.Property(x => x.EmbeddingModel).HasMaxLength(120).IsRequired();
            e.Property(x => x.UploadedByName).HasMaxLength(120).IsRequired();
            e.HasIndex(x => new { x.WorkspaceId, x.Number }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.Sha256 }).IsUnique();
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("ck_documents_size", "size_bytes > 0 AND size_bytes <= 10485760"));
        });
        b.Entity<KnowledgeChunk>(e =>
        {
            e.ToTable("chunks", "knowledge");
            e.Property(x => x.Text).IsRequired();
            e.Property(x => x.Embedding).HasColumnType("real[]").IsRequired();
            e.Property(x => x.InjectionSignal).HasMaxLength(80);
            e.HasIndex(x => new { x.DocumentId, x.Index }).IsUnique();
            e.HasIndex(x => x.WorkspaceId);
            e.HasOne<KnowledgeDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("ck_chunks_dimensions", $"cardinality(embedding) = {KnowledgeChunk.EmbeddingDimensions}"));
        });
        b.Entity<KnowledgeQuery>(e =>
        {
            e.ToTable("queries", "knowledge");
            e.Property(x => x.UserName).HasMaxLength(120).IsRequired();
            e.Property(x => x.RoleKey).HasMaxLength(40);
            e.Property(x => x.Question).HasMaxLength(1000).IsRequired();
            e.Property(x => x.Mode).HasMaxLength(16).IsRequired();
            e.Property(x => x.Model).HasMaxLength(120);
            e.Property(x => x.RetrievalJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.CitationsJson).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => new { x.WorkspaceId, x.UserId, x.CreatedAt });
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<ForecastSeries>(e =>
        {
            e.ToTable("forecast_series", "intelligence");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ModelKey).HasMaxLength(32).IsRequired();
            e.Property(x => x.ModelLabel).HasMaxLength(120).IsRequired();
            e.Property(x => x.SelectionReason).HasMaxLength(300).IsRequired();
            e.Property(x => x.IntervalNote).HasMaxLength(300);
            e.Property(x => x.ReplenishmentBasis).HasMaxLength(600).IsRequired();
            e.Property(x => x.UnusualDaysJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.HistoryUnits).HasPrecision(18, 4);
            e.Property(x => x.WeeklyAcf).HasPrecision(8, 4);
            e.Property(x => x.ForecastUnits).HasPrecision(18, 4);
            e.Property(x => x.ForecastUpperUnits).HasPrecision(18, 4);
            e.HasIndex(x => new { x.RunId, x.WarehouseId, x.ProductId }).IsUnique();
            e.HasIndex(x => new { x.WorkspaceId, x.WarehouseId, x.ProductId });
            e.HasOne<Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Evaluations).WithOne().HasForeignKey(x => x.SeriesId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Points).WithOne().HasForeignKey(x => x.SeriesId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Attributions).WithOne().HasForeignKey(x => x.SeriesId).OnDelete(DeleteBehavior.Cascade);
            e.ToTable(t => t.HasCheckConstraint("ck_forecast_series_order", "recommended_order_units >= 0"));
        });
        b.Entity<ForecastEvaluation>(e =>
        {
            e.ToTable("forecast_evaluations", "intelligence");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ModelKey).HasMaxLength(32).IsRequired();
            foreach (var p in new[] { nameof(ForecastEvaluation.Mae), nameof(ForecastEvaluation.Rmse), nameof(ForecastEvaluation.Wape),
                         nameof(ForecastEvaluation.Mase), nameof(ForecastEvaluation.Bias), nameof(ForecastEvaluation.SumAbsError), nameof(ForecastEvaluation.SumAbsActual) })
                e.Property(p).HasPrecision(18, 6);
            e.HasIndex(x => new { x.SeriesId, x.ModelKey }).IsUnique();
        });
        b.Entity<ForecastPoint>(e =>
        {
            e.ToTable("forecast_points", "intelligence");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            foreach (var p in new[] { nameof(ForecastPoint.Predicted), nameof(ForecastPoint.Lower), nameof(ForecastPoint.Upper), nameof(ForecastPoint.Actual) })
                e.Property(p).HasPrecision(18, 4);
            e.HasIndex(x => new { x.SeriesId, x.Kind, x.Day }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_forecast_points_nonnegative", "predicted >= 0 and (lower is null or lower >= 0)"));
        });
        b.Entity<FeatureAttribution>(e =>
        {
            e.ToTable("feature_attributions", "intelligence");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Feature).HasMaxLength(32).IsRequired();
            e.Property(x => x.Method).HasMaxLength(64).IsRequired();
            foreach (var p in new[] { nameof(FeatureAttribution.MeanAbsContribution), nameof(FeatureAttribution.MeanContribution),
                         nameof(FeatureAttribution.MeanValue), nameof(FeatureAttribution.BaseValue) })
                e.Property(p).HasPrecision(18, 6);
            e.HasIndex(x => new { x.SeriesId, x.Feature }).IsUnique();
        });
    }

    /// <summary>Every IWorkspaceScoped entity is filtered to the caller's workspace — the core tenant-isolation guarantee.</summary>
    private void ApplyTenantFilters(ModelBuilder b)
    {
        foreach (var type in b.Model.GetEntityTypes().Where(t => typeof(IWorkspaceScoped).IsAssignableFrom(t.ClrType)))
        {
            var method = typeof(AppDbContext).GetMethod(nameof(BuildFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(type.ClrType);
            b.Entity(type.ClrType).HasQueryFilter((LambdaExpression)method.Invoke(this, null)!);
        }
    }

    private Expression<Func<T, bool>> BuildFilter<T>() where T : IWorkspaceScoped => e => e.WorkspaceId == CurrentWorkspaceId;
}

using Metaspatial.Domain.Access;
using Metaspatial.Domain.Audit;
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
using Microsoft.EntityFrameworkCore;

namespace Metaspatial.Application.Abstractions;

/// <summary>
/// Persistence boundary. Workspace-scoped sets are automatically filtered to the current tenant;
/// cross-tenant reads must go through IgnoreQueryFilters and are limited to access resolution.
/// </summary>
public interface IAppDbContext
{
    DbSet<Organization> Organizations { get; }
    DbSet<Workspace> Workspaces { get; }
    DbSet<Role> Roles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<PermissionRecord> PermissionRecords { get; }
    DbSet<WorkspaceMember> WorkspaceMembers { get; }
    DbSet<UserInvitation> UserInvitations { get; }
    DbSet<AuditEvent> AuditEvents { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<WarehouseZone> WarehouseZones { get; }
    DbSet<TransportLane> TransportLanes { get; }
    DbSet<Product> Products { get; }
    DbSet<Category> Categories { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<InventoryBalance> InventoryBalances { get; }
    DbSet<Vehicle> Vehicles { get; }
    DbSet<Shipment> Shipments { get; }
    DbSet<ShipmentLine> ShipmentLines { get; }
    DbSet<TrackingSession> TrackingSessions { get; }
    DbSet<VehiclePosition> VehiclePositions { get; }
    DbSet<SimulationEvent> SimulationEvents { get; }
    DbSet<SimulationBaseline> SimulationBaselines { get; }
    DbSet<Directive> Directives { get; }
    DbSet<AgentTask> AgentTasks { get; }
    DbSet<Proposal> Proposals { get; }
    DbSet<ProposalDecision> ProposalDecisions { get; }
    DbSet<SupplierOrder> SupplierOrders { get; }
    DbSet<Disruption> Disruptions { get; }
    DbSet<SimulationCheckpoint> SimulationCheckpoints { get; }
    DbSet<Scenario> Scenarios { get; }
    DbSet<Supplier> Suppliers { get; }
    DbSet<Rfq> Rfqs { get; }
    DbSet<RfqQuote> RfqQuotes { get; }
    DbSet<ModelVersion> ModelVersions { get; }
    DbSet<ForecastRun> ForecastRuns { get; }
    DbSet<ForecastSeries> ForecastSeries { get; }
    DbSet<OptimizationRun> OptimizationRuns { get; }
    DbSet<RiskSimulation> RiskSimulations { get; }
    DbSet<KnowledgeDocument> KnowledgeDocuments { get; }
    DbSet<KnowledgeChunk> KnowledgeChunks { get; }
    DbSet<KnowledgeQuery> KnowledgeQueries { get; }
    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public sealed record UserInfo(Guid Id, string DisplayName, string Email);

/// <summary>Reads identity users without exposing the identity store to the application layer.</summary>
public interface IUserDirectory
{
    Task<IReadOnlyDictionary<Guid, UserInfo>> GetAsync(IEnumerable<Guid> userIds, CancellationToken ct);
}

public interface IAuditLog
{
    /// <summary>Stages an audit record in the current unit of work (saved with the business change).</summary>
    void Record(string action, string resourceType, string? resourceId, AuditOutcome outcome,
        object? before = null, object? after = null, string? detail = null);

    /// <summary>Writes an audit record immediately (used for denials and failures).</summary>
    Task RecordNowAsync(string action, string resourceType, string? resourceId, AuditOutcome outcome, string? detail = null,
        CancellationToken ct = default);
}

public sealed class NotFoundException(string message) : Exception(message);
public sealed class ForbiddenException(string message) : Exception(message);
public sealed class ConflictException(string message) : Exception(message);

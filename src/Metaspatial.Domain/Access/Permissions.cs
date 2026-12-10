namespace Metaspatial.Domain.Access;

/// <summary>Central catalog of every permission in the platform. Backend authorization checks these keys.</summary>
public static class Permissions
{
    public const string OverviewRead = "overview.read";
    public const string NetworkRead = "network.read";
    public const string InventoryRead = "inventory.read";
    public const string InventoryPropose = "inventory.propose";
    public const string InventoryRecord = "inventory.record";
    public const string MasterDataManage = "masterdata.manage";
    public const string ProcurementRead = "procurement.read";
    public const string ProcurementManage = "procurement.manage";
    public const string LogisticsRead = "logistics.read";
    public const string LogisticsManage = "logistics.manage";
    public const string FinanceRead = "finance.read";
    public const string SimulationRun = "simulation.run";
    public const string DirectivesSubmit = "directives.submit";
    public const string ApprovalsDecide = "approvals.decide";
    public const string AgentsRead = "agents.read";
    public const string MembersRead = "members.read";
    public const string MembersManage = "members.manage";
    public const string RolesManage = "roles.manage";
    public const string AuditRead = "audit.read";
    public const string WorkspaceManage = "workspace.manage";
    public const string IntelligenceRead = "intelligence.read";
    public const string IntelligenceRun = "intelligence.run";
    public const string KnowledgeRead = "knowledge.read";
    public const string KnowledgeManage = "knowledge.manage";

    public sealed record Definition(string Key, string Module, string Description);

    public static readonly IReadOnlyList<Definition> All =
    [
        new(OverviewRead, "Overview", "View executive overview and KPIs"),
        new(NetworkRead, "Network", "View the supply chain twin, warehouses and routes"),
        new(InventoryRead, "Inventory", "View SKUs, stock balances and movements"),
        new(InventoryPropose, "Inventory", "Create replenishment and transfer proposals"),
        new(InventoryRecord, "Inventory", "Record receipts, sales, transfers, adjustments and stock counts; import stock and sales"),
        new(MasterDataManage, "Master data", "Maintain categories, sites, lanes, fleet, products, suppliers and stock policies; import them from CSV"),
        new(ProcurementRead, "Procurement", "View suppliers, quotes and purchase orders"),
        new(ProcurementManage, "Procurement", "Manage suppliers, RFQs and purchase orders"),
        new(LogisticsRead, "Logistics", "View shipments, fleet and routes"),
        new(LogisticsManage, "Logistics", "Create dispatches and reroute shipments"),
        new(FinanceRead, "Finance", "View costs, budgets and financial impact"),
        new(SimulationRun, "Simulation", "Run simulations and what-if scenarios"),
        new(DirectivesSubmit, "Command", "Submit enterprise directives to the AI workforce"),
        new(ApprovalsDecide, "Approvals", "Approve or reject proposals within role limits"),
        new(AgentsRead, "AI Workforce", "Inspect agent executions and history"),
        new(MembersRead, "Administration", "View workspace members"),
        new(MembersManage, "Administration", "Invite members and assign roles"),
        new(RolesManage, "Administration", "Edit role permissions"),
        new(AuditRead, "Administration", "Inspect audit records"),
        new(WorkspaceManage, "Administration", "Configure workspace settings"),
        new(IntelligenceRead, "Intelligence", "View demand forecasts, optimisation runs, Monte Carlo results and model explanations"),
        new(IntelligenceRun, "Intelligence", "Run demand forecasts, optimisations and Monte Carlo simulations"),
        new(KnowledgeRead, "Knowledge", "Ask the copilot and read documents shared with your role"),
        new(KnowledgeManage, "Knowledge", "Upload, restrict and delete documents"),
    ];

    public static bool Exists(string key) => All.Any(p => p.Key == key);
}

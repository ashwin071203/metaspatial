using Metaspatial.Api.Security;
using Metaspatial.Infrastructure.Identity;
using Metaspatial.Application.Access;
using Metaspatial.Application.Admin;
using Metaspatial.Application.Inventory;
using Metaspatial.Application.Network;
using Metaspatial.Application.Overview;
using Metaspatial.Application.Directives;
using Metaspatial.Application.Proposals;
using Metaspatial.Application.Simulation;
using Metaspatial.Application.Scenarios;
using Metaspatial.Contracts.Scenarios;
using Metaspatial.Application.Operations;
using Metaspatial.Contracts.Operations;
using Metaspatial.Contracts.Directives;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Contracts.Simulation;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Admin;
using Metaspatial.Contracts.Auth;
using Metaspatial.Contracts.Inventory;
using Metaspatial.Contracts.MasterData;
using Metaspatial.Contracts.Network;
using Metaspatial.Contracts.Overview;
using Metaspatial.Domain.Access;

namespace Metaspatial.Api.Endpoints;

public static class WorkspaceEndpoints
{
    public static void MapWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        var ws = app.MapGroup("/api/v1/workspaces/{workspaceId:guid}")
            .RequireAuthorization()
            .AddEndpointFilter<WorkspaceAccessFilter>();

        ws.MapGet("/context", async (Guid workspaceId, AccessService access, TenantContext tenant, CancellationToken ct) =>
            {
                var resolved = await access.ResolveAsync(tenant.UserId!.Value, workspaceId, ct);
                return resolved is null ? Results.NotFound() : Results.Ok(AccessService.ToDto(resolved));
            })
            .AllowAnyMember().WithTags("Workspace").Produces<WorkspaceContextDto>();

        ws.MapGet("/overview", (OverviewQueries q, CancellationToken ct) => q.GetAsync(ct))
            .RequirePermission(Permissions.OverviewRead).WithTags("Overview").Produces<OverviewDto>();

        ws.MapGet("/network", (NetworkQueries q, CancellationToken ct) => q.GetSnapshotAsync(ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Network").Produces<NetworkSnapshotDto>();

        ws.MapGet("/warehouses/{warehouseId:guid}", (Guid warehouseId, NetworkQueries q, CancellationToken ct) => q.GetWarehouseAsync(warehouseId, ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Network").Produces<WarehouseDetailDto>();

        ws.MapGet("/inventory", (Guid? warehouseId, string? category, string? status, string? search, string? sort, int? page, int? pageSize,
                InventoryQueries q, CancellationToken ct) =>
                q.ListAsync(new InventoryQuery(warehouseId, category, status, search, sort, page ?? 1, pageSize ?? 50), ct))
            .RequirePermission(Permissions.InventoryRead).WithTags("Inventory").Produces<PagedResult<InventoryRowDto>>();

        // Stock ledger: movements recorded by hand or imported from CSV (live workspaces).
        ws.MapGet("/inventory/movements", (Guid? warehouseId, Guid? productId, string? kind, int? page, int? pageSize, StockLedgerService s, CancellationToken ct) =>
                s.ListAsync(warehouseId, productId, kind, page, pageSize, ct))
            .RequirePermission(Permissions.InventoryRead).WithTags("Inventory").Produces<PagedResult<StockMovementDto>>();
        ws.MapPost("/inventory/movements", (RecordMovementRequest req, StockLedgerService s, CancellationToken ct) => s.RecordAsync(req, ct))
            .RequirePermission(Permissions.InventoryRecord).WithTags("Inventory").Produces<RecordedMovementDto>();
        ws.MapGet("/inventory/imports", () => StockImporter.Definitions.Select(d => d.ToDto()).ToList())
            .RequirePermission(Permissions.InventoryRead).WithTags("Inventory").Produces<List<ImportKindDto>>();
        ws.MapGet("/inventory/imports/{kind}/template.csv", (string kind) =>
                StockImporter.Find(kind) is { } def ? MasterDataEndpoints.CsvFile($"{kind}-template.csv", def.Template()) : Results.NotFound())
            .RequirePermission(Permissions.InventoryRead).WithTags("Inventory");
        ws.MapPost("/inventory/imports/{kind}", async (string kind, bool? dryRun, HttpRequest request, StockImporter importer, CancellationToken ct) =>
                await importer.ImportAsync(kind, await MasterDataEndpoints.ReadCsvAsync(request, ct), dryRun ?? false, ct))
            .RequirePermission(Permissions.InventoryRecord).WithTags("Inventory").Accepts<string>("text/csv").Produces<ImportResultDto>();

        ws.MapMasterDataEndpoints();
        ws.MapIntelligenceEndpoints();
        ws.MapKnowledgeEndpoints();

        var admin = ws.MapGroup("/admin").WithTags("Administration");
        admin.MapGet("/members", (AdminService s, CancellationToken ct) => s.ListMembersAsync(ct))
            .RequirePermission(Permissions.MembersRead).Produces<IReadOnlyList<MemberDto>>();
        admin.MapPut("/members/{memberId:guid}/role", (Guid memberId, AssignRoleRequest req, AdminService s, CancellationToken ct) =>
                s.AssignRoleAsync(memberId, req, ct))
            .RequirePermission(Permissions.MembersManage).Produces<MemberDto>();
        admin.MapGet("/roles", (AdminService s, CancellationToken ct) => s.ListRolesAsync(ct))
            .RequirePermission(Permissions.MembersRead).Produces<IReadOnlyList<RoleDto>>();
        admin.MapPut("/roles/{roleId:guid}", (Guid roleId, UpdateRoleRequest req, AdminService s, CancellationToken ct) =>
                s.UpdateRoleAsync(roleId, req, ct))
            .RequirePermission(Permissions.RolesManage).Produces<RoleDto>();
        admin.MapGet("/permissions", () => AdminService.ListPermissions())
            .RequirePermission(Permissions.MembersRead).Produces<IReadOnlyList<PermissionDto>>();
        admin.MapDelete("/members/{memberId:guid}", async (Guid memberId, AccountService s, CancellationToken ct) =>
            {
                await s.RemoveMemberAsync(memberId, ct);
                return Results.NoContent();
            })
            .RequirePermission(Permissions.MembersManage);
        admin.MapPost("/members/{memberId:guid}/password-reset-link", (Guid memberId, AccountService s, CancellationToken ct) =>
                s.CreateResetLinkAsync(memberId, ct))
            .RequirePermission(Permissions.MembersManage).Produces<PasswordResetLinkDto>();
        admin.MapGet("/invitations", (AccountService s, CancellationToken ct) => s.ListInvitationsAsync(ct))
            .RequirePermission(Permissions.MembersManage).Produces<IReadOnlyList<InvitationDto>>();
        admin.MapPost("/invitations", (InviteMemberRequest req, AccountService s, CancellationToken ct) => s.InviteAsync(req, ct))
            .RequirePermission(Permissions.MembersManage).Produces<InvitationLinkDto>();
        admin.MapPost("/invitations/{id:guid}/renew", (Guid id, AccountService s, CancellationToken ct) => s.RenewInvitationAsync(id, ct))
            .RequirePermission(Permissions.MembersManage).Produces<InvitationLinkDto>();
        admin.MapDelete("/invitations/{id:guid}", async (Guid id, AccountService s, CancellationToken ct) =>
            {
                await s.RevokeInvitationAsync(id, ct);
                return Results.NoContent();
            })
            .RequirePermission(Permissions.MembersManage);

        ws.MapGet("/audit", (string? outcome, string? action, int? page, int? pageSize, AdminService s, CancellationToken ct) =>
                s.ListAuditAsync(new AuditQuery(outcome, action, page ?? 1, pageSize ?? 50), ct))
            .RequirePermission(Permissions.AuditRead).WithTags("Audit").Produces<PagedResult<AuditEventDto>>();

        ws.MapGet("/simulation", (SimulationService s, CancellationToken ct) => s.GetStateAsync(ct))
            .AllowAnyMember().WithTags("Simulation").Produces<SimulationStateDto>();

        ws.MapPost("/simulation/control", (SimulationControlRequest req, SimulationService s, CancellationToken ct) => s.ControlAsync(req, ct))
            .RequirePermission(Permissions.SimulationRun).WithTags("Simulation").Produces<SimulationStateDto>();

        ws.MapGet("/simulation/events", (int? limit, string? severity, SimulationService s, CancellationToken ct) =>
                s.GetEventsAsync(limit, severity, ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Simulation").Produces<IReadOnlyList<SimulationEventDto>>();

        ws.MapPost("/directives/parse", (DirectiveTextRequest req, DirectiveService s, CancellationToken ct) => s.ParseAsync(req, ct))
            .RequirePermission(Permissions.DirectivesSubmit).WithTags("Directives").Produces<DirectiveInterpretationDto>();

        // AI reading (Claude) of a directive, validated server-side; falls back to the built-in reading.
        ws.MapGet("/directives/assistant", (DirectiveService s) => s.AssistantStatus())
            .RequirePermission(Permissions.DirectivesSubmit).WithTags("Directives").Produces<AssistantStatusDto>();
        ws.MapPost("/directives/interpret", (DirectiveTextRequest req, DirectiveService s, CancellationToken ct) => s.InterpretWithAiAsync(req, ct))
            .RequirePermission(Permissions.DirectivesSubmit).RequireRateLimiting("ai").WithTags("Directives").Produces<DirectiveInterpretationDto>();

        ws.MapPost("/directives", async (Guid workspaceId, DirectiveTextRequest req, DirectiveService s, CancellationToken ct) =>
            {
                var created = await s.SubmitAsync(req, ct);
                return Results.Accepted($"/api/v1/workspaces/{workspaceId}/directives/{created.Directive.Id}", created);
            })
            .RequirePermission(Permissions.DirectivesSubmit).WithTags("Directives").Produces<DirectiveDetailDto>(StatusCodes.Status202Accepted);

        ws.MapGet("/directives", (int? limit, DirectiveService s, CancellationToken ct) => s.ListAsync(limit, ct))
            .RequirePermission(Permissions.AgentsRead).WithTags("Directives").Produces<IReadOnlyList<DirectiveSummaryDto>>();

        ws.MapGet("/directives/{id:guid}", (Guid id, DirectiveService s, CancellationToken ct) => s.GetAsync(id, ct))
            .RequirePermission(Permissions.AgentsRead).WithTags("Directives").Produces<DirectiveDetailDto>();

        ws.MapPost("/directives/{id:guid}/proposals", async (Guid workspaceId, Guid id, CreateProposalRequest req, ProposalService s, CancellationToken ct) =>
            {
                var created = await s.CreateAsync(id, req, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/proposals/{created.Proposal.Id}", created);
            })
            .RequirePermission(Permissions.InventoryPropose).WithTags("Approvals").Produces<ProposalDetailDto>(StatusCodes.Status201Created);

        ws.MapGet("/proposals", (string? status, Guid? directiveId, ProposalService s, CancellationToken ct) => s.ListAsync(status, directiveId, ct))
            .RequirePermission(Permissions.AgentsRead).WithTags("Approvals").Produces<IReadOnlyList<ProposalSummaryDto>>();

        ws.MapGet("/proposals/previews", (ProposalService s, CancellationToken ct) => s.PreviewsAsync(ct))
            .RequirePermission(Permissions.AgentsRead).WithTags("Approvals").Produces<IReadOnlyList<ProposalPreviewDto>>();

        ws.MapGet("/proposals/{id:guid}", (Guid id, ProposalService s, CancellationToken ct) => s.GetAsync(id, ct))
            .RequirePermission(Permissions.AgentsRead).WithTags("Approvals").Produces<ProposalDetailDto>();

        // Decision lineage: Predict → Optimize → Simulate → Explain → Validate → Approve → Execute, from stored records. Read-only.
        ws.MapGet("/proposals/{id:guid}/lineage", (Guid id, Application.Governance.GovernanceService s, CancellationToken ct) => s.LineageAsync(id, ct))
            .RequirePermission(Permissions.AgentsRead).WithTags("Approvals").Produces<Contracts.Governance.DecisionLineageDto>();

        ws.MapPost("/proposals/{id:guid}/approve", (Guid id, DecisionRequest req, ProposalService s, CancellationToken ct) => s.ApproveAsync(id, req, ct))
            .RequirePermission(Permissions.ApprovalsDecide).WithTags("Approvals").Produces<ProposalDetailDto>();

        ws.MapPost("/proposals/{id:guid}/reject", (Guid id, DecisionRequest req, ProposalService s, CancellationToken ct) => s.RejectAsync(id, req, ct))
            .RequirePermission(Permissions.ApprovalsDecide).WithTags("Approvals").Produces<ProposalDetailDto>();

        ws.MapPost("/proposals/{id:guid}/withdraw", (Guid id, ProposalService s, CancellationToken ct) => s.WithdrawAsync(id, ct))
            .RequirePermission(Permissions.InventoryPropose).WithTags("Approvals").Produces<ProposalDetailDto>();

        // Scenario Studio: checkpoints, live disruptions and what-if scenarios. Reading needs network.read; changing the
        // simulation (capturing, restoring, injecting, running) needs simulation.run.
        ws.MapGet("/checkpoints", (CheckpointService s, CancellationToken ct) => s.ListAsync(ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Scenarios").Produces<IReadOnlyList<CheckpointDto>>();

        ws.MapPost("/checkpoints", async (Guid workspaceId, CaptureCheckpointRequest req, CheckpointService s, CancellationToken ct) =>
            {
                var created = await s.CaptureAsync(req, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/checkpoints/{created.Id}", created);
            })
            .RequirePermission(Permissions.SimulationRun).WithTags("Scenarios").Produces<CheckpointDto>(StatusCodes.Status201Created);

        ws.MapPost("/checkpoints/{id:guid}/restore", (Guid id, CheckpointService s, CancellationToken ct) => s.RestoreAsync(id, ct))
            .RequirePermission(Permissions.SimulationRun).WithTags("Scenarios").Produces<SimulationStateDto>();

        ws.MapDelete("/checkpoints/{id:guid}", async (Guid id, CheckpointService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(id, ct);
                return Results.NoContent();
            })
            .RequirePermission(Permissions.SimulationRun).WithTags("Scenarios").Produces(StatusCodes.Status204NoContent);

        ws.MapGet("/disruptions", (DisruptionService s, CancellationToken ct) => s.ListAsync(ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Scenarios").Produces<IReadOnlyList<LiveDisruptionDto>>();

        ws.MapPost("/disruptions", (InjectDisruptionsRequest req, DisruptionService s, CancellationToken ct) => s.InjectAsync(req, null, ct))
            .RequirePermission(Permissions.SimulationRun).WithTags("Scenarios").Produces<IReadOnlyList<LiveDisruptionDto>>();

        ws.MapPost("/disruptions/{id:guid}/cancel", (Guid id, DisruptionService s, CancellationToken ct) => s.CancelAsync(id, ct))
            .RequirePermission(Permissions.SimulationRun).WithTags("Scenarios").Produces<LiveDisruptionDto>();

        ws.MapGet("/scenarios", (ScenarioService s, CancellationToken ct) => s.ListAsync(ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Scenarios").Produces<IReadOnlyList<ScenarioSummaryDto>>();

        ws.MapPost("/scenarios", async (Guid workspaceId, CreateScenarioRequest req, ScenarioService s, CancellationToken ct) =>
            {
                var created = await s.CreateAsync(req, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/scenarios/{created.Scenario.Id}", created);
            })
            .RequirePermission(Permissions.SimulationRun).WithTags("Scenarios").Produces<ScenarioDetailDto>(StatusCodes.Status201Created);

        ws.MapGet("/scenarios/{id:guid}", (Guid id, ScenarioService s, CancellationToken ct) => s.GetAsync(id, ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Scenarios").Produces<ScenarioDetailDto>();

        ws.MapGet("/scenarios/{id:guid}/report.csv", async (Guid id, ScenarioService s, CancellationToken ct) =>
            {
                var (name, csv) = await s.ReportCsvAsync(id, ct);
                return Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv", name);
            })
            .RequirePermission(Permissions.NetworkRead).WithTags("Scenarios").Produces(StatusCodes.Status200OK, contentType: "text/csv");

        ws.MapPost("/scenarios/{id:guid}/inject", (Guid id, ScenarioService s, CancellationToken ct) => s.InjectAsync(id, ct))
            .RequirePermission(Permissions.SimulationRun).WithTags("Scenarios").Produces<IReadOnlyList<LiveDisruptionDto>>();

        // Procurement: suppliers, RFQs (quotes are simulated on issue), awards into purchase orders.
        ws.MapGet("/procurement/suppliers", (ProcurementService s, CancellationToken ct) => s.SuppliersAsync(ct))
            .RequirePermission(Permissions.ProcurementRead).WithTags("Procurement").Produces<IReadOnlyList<SupplierScorecardDto>>();
        ws.MapGet("/procurement/rfqs", (string? status, ProcurementService s, CancellationToken ct) => s.RfqsAsync(status, ct))
            .RequirePermission(Permissions.ProcurementRead).WithTags("Procurement").Produces<IReadOnlyList<RfqSummaryDto>>();
        ws.MapPost("/procurement/rfqs", async (Guid workspaceId, CreateRfqRequest req, ProcurementService s, CancellationToken ct) =>
            {
                var created = await s.CreateRfqAsync(req, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/procurement/rfqs/{created.Rfq.Id}", created);
            })
            .RequirePermission(Permissions.ProcurementManage).WithTags("Procurement").Produces<RfqDetailDto>(StatusCodes.Status201Created);
        ws.MapGet("/procurement/rfqs/{id:guid}", (Guid id, ProcurementService s, CancellationToken ct) => s.GetRfqAsync(id, ct))
            .RequirePermission(Permissions.ProcurementRead).WithTags("Procurement").Produces<RfqDetailDto>();
        ws.MapPost("/procurement/rfqs/{id:guid}/award", (Guid id, AwardRequest req, ProcurementService s, CancellationToken ct) => s.AwardAsync(id, req, ct))
            .RequirePermission(Permissions.ProcurementManage).WithTags("Procurement").Produces<RfqDetailDto>();
        ws.MapPost("/procurement/rfqs/{id:guid}/cancel", (Guid id, ProcurementService s, CancellationToken ct) => s.CancelRfqAsync(id, ct))
            .RequirePermission(Permissions.ProcurementManage).WithTags("Procurement").Produces<RfqDetailDto>();
        ws.MapGet("/procurement/purchase-orders", (string? status, ProcurementService s, CancellationToken ct) => s.PurchaseOrdersAsync(status, ct))
            .RequirePermission(Permissions.ProcurementRead).WithTags("Procurement").Produces<IReadOnlyList<PurchaseOrderDto>>();

        // Live purchase orders: placed at the supplier's price, received into stock through the ledger.
        ws.MapPost("/procurement/purchase-orders", (PlaceOrderRequest req, ProcurementService s, CancellationToken ct) => s.PlaceOrderAsync(req, ct))
            .RequirePermission(Permissions.ProcurementManage).WithTags("Procurement").Produces<PurchaseOrderDto>();
        ws.MapPost("/procurement/purchase-orders/{id:guid}/receive", (Guid id, ReceiveOrderRequest req, ProcurementService s, CancellationToken ct) => s.ReceiveOrderAsync(id, req, ct))
            .RequirePermission(Permissions.InventoryRecord).WithTags("Procurement").Produces<PurchaseOrderDto>();
        ws.MapPost("/procurement/purchase-orders/{id:guid}/cancel", (Guid id, ProcurementService s, CancellationToken ct) => s.CancelOrderAsync(id, ct))
            .RequirePermission(Permissions.ProcurementManage).WithTags("Procurement").Produces<PurchaseOrderDto>();

        // Logistics: fleet, lanes, shipments and manual dispatch.
        ws.MapGet("/logistics", (LogisticsService s, CancellationToken ct) => s.OverviewAsync(ct))
            .RequirePermission(Permissions.LogisticsRead).WithTags("Logistics").Produces<LogisticsOverviewDto>();
        ws.MapGet("/logistics/dispatch-options/{warehouseId:guid}", (Guid warehouseId, LogisticsService s, CancellationToken ct) => s.OptionsAsync(warehouseId, ct))
            .RequirePermission(Permissions.LogisticsManage).WithTags("Logistics").Produces<DispatchOptionsDto>();
        ws.MapPost("/logistics/dispatches", (DispatchRequest req, LogisticsService s, CancellationToken ct) => s.DispatchAsync(req, ct))
            .RequirePermission(Permissions.LogisticsManage).WithTags("Logistics").Produces<LogisticsShipmentDto>();
        ws.MapPost("/logistics/shipments/{id:guid}/cancel", (Guid id, LogisticsService s, CancellationToken ct) => s.CancelAsync(id, ct))
            .RequirePermission(Permissions.LogisticsManage).WithTags("Logistics").Produces<LogisticsShipmentDto>();
        ws.MapPost("/logistics/shipments/{id:guid}/depart", (Guid id, LogisticsService s, CancellationToken ct) => s.DepartAsync(id, ct))
            .RequirePermission(Permissions.LogisticsManage).WithTags("Logistics").Produces<LogisticsShipmentDto>();
        ws.MapPost("/logistics/shipments/{id:guid}/deliver", (Guid id, LogisticsService s, CancellationToken ct) => s.DeliverAsync(id, ct))
            .RequirePermission(Permissions.LogisticsManage).WithTags("Logistics").Produces<LogisticsShipmentDto>();
        // GPS from the driver's phone: the dispatcher makes the link; TrackingEndpoints is the phone's side.
        ws.MapPost("/logistics/shipments/{id:guid}/tracking-link", (Guid id, TrackingService s, CancellationToken ct) => s.CreateLinkAsync(id, ct))
            .RequirePermission(Permissions.LogisticsManage).WithTags("Logistics").Produces<Metaspatial.Contracts.Tracking.TrackingLinkDto>();
        ws.MapGet("/logistics/shipments/{id:guid}/route", (Guid id, TrackingService s, CancellationToken ct) => s.RouteAsync(id, ct))
            .RequirePermission(Permissions.NetworkRead).WithTags("Logistics").Produces<List<Metaspatial.Contracts.Tracking.RoutePointDto>>();

        // Finance: the money view of the simulated run.
        ws.MapGet("/finance/summary", (FinanceService s, CancellationToken ct) => s.SummaryAsync(ct))
            .RequirePermission(Permissions.FinanceRead).WithTags("Finance").Produces<FinanceSummaryDto>();
    }
}

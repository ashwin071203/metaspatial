using Metaspatial.Api.Security;
using Metaspatial.Application.Intelligence;
using Metaspatial.Application.Proposals;
using Metaspatial.Contracts;
using Metaspatial.Contracts.Intelligence;
using Metaspatial.Contracts.Proposals;
using Metaspatial.Domain.Access;

namespace Metaspatial.Api.Endpoints;

/// <summary>
/// Demand intelligence under /api/v1/workspaces/{workspaceId}/intelligence. Like every workspace route these pass the access filter:
/// membership (404 otherwise) and the declared permission (403 otherwise).
/// </summary>
public static class IntelligenceEndpoints
{
    public static void MapIntelligenceEndpoints(this RouteGroupBuilder ws)
    {
        var g = ws.MapGroup("/intelligence").WithTags("Intelligence");

        g.MapGet("/status", async (IMlService ml, CancellationToken ct) =>
            {
                if (!ml.Enabled) return new MlStatusDto(false, false, null, null, null, null, [], "The ML service is not configured (Ml:BaseUrl).");
                try
                {
                    var i = await ml.InfoAsync(ct);
                    return new MlStatusDto(true, true, i.ServiceVersion, i.ForecastModelVersion, i.Solver, i.EmbeddingModel,
                        i.ForecastModels.Select(m => new ForecastModelInfoDto(m.Key, m.Label, m.MinHistoryDays, m.Attribution)).ToList(), null);
                }
                catch (MlUnavailableException ex)
                {
                    return new MlStatusDto(true, false, null, null, null, null, [], ex.Message);
                }
            })
            .RequirePermission(Permissions.IntelligenceRead).Produces<MlStatusDto>();

        g.MapPost("/forecasts", async (Guid workspaceId, CreateForecastRequest req, ForecastService s, CancellationToken ct) =>
            {
                var created = await s.CreateAsync(req, ct);
                return Results.Accepted($"/api/v1/workspaces/{workspaceId}/intelligence/forecasts/{created.Run.Id}", created);
            })
            .RequirePermission(Permissions.IntelligenceRun).Produces<ForecastRunDto>(StatusCodes.Status202Accepted);

        g.MapGet("/forecasts", (int? page, int? pageSize, ForecastService s, CancellationToken ct) => s.ListAsync(page, pageSize, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<PagedResult<ForecastRunSummaryDto>>();

        g.MapGet("/forecasts/{id:guid}", (Guid id, ForecastService s, CancellationToken ct) => s.GetAsync(id, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<ForecastRunDto>();

        g.MapGet("/forecasts/{id:guid}/evaluation", (Guid id, ForecastService s, CancellationToken ct) => s.EvaluationAsync(id, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<ForecastEvaluationDto>();

        g.MapGet("/forecasts/{id:guid}/series/{seriesId:guid}", (Guid id, Guid seriesId, ForecastService s, CancellationToken ct) => s.GetSeriesAsync(id, seriesId, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<ForecastSeriesDetailDto>();

        // Optimisation: synchronous (the solver has a time limit of at most 60 s). Runs change nothing; plans take effect only as approved proposals.
        g.MapPost("/optimizations", async (Guid workspaceId, CreateOptimizationRequest req, OptimizationService s, CancellationToken ct) =>
            {
                var created = await s.CreateAsync(req, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/intelligence/optimizations/{created.Run.Id}", created);
            })
            .RequirePermission(Permissions.IntelligenceRun).Produces<OptimizationRunDto>(StatusCodes.Status201Created);

        g.MapGet("/optimizations", (int? page, int? pageSize, OptimizationService s, CancellationToken ct) => s.ListAsync(page, pageSize, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<PagedResult<OptimizationRunSummaryDto>>();

        g.MapGet("/optimizations/{id:guid}", (Guid id, OptimizationService s, CancellationToken ct) => s.GetAsync(id, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<OptimizationRunDto>();

        g.MapPost("/optimizations/{id:guid}/proposals", async (Guid workspaceId, Guid id, CreateProposalRequest req, ProposalService s, CancellationToken ct) =>
            {
                var created = await s.CreateFromOptimizationAsync(id, req, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/proposals/{created.Proposal.Id}", created);
            })
            .RequirePermission(Permissions.InventoryPropose).Produces<ProposalDetailDto>(StatusCodes.Status201Created);

        // Governance: the model registry (global rows describing code, not tenant data).
        g.MapGet("/models", (Application.Governance.GovernanceService s, CancellationToken ct) => s.ModelsAsync(ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<IReadOnlyList<Contracts.Governance.ModelVersionDto>>();

        // Predictive twin: seeded Monte Carlo risk projection, optionally with a proposal or optimisation plan applied. Read-only.
        g.MapPost("/simulations", async (Guid workspaceId, CreateRiskSimulationRequest req, RiskSimulationService s, CancellationToken ct) =>
            {
                var created = await s.CreateAsync(req, ct);
                return Results.Created($"/api/v1/workspaces/{workspaceId}/intelligence/simulations/{created.Simulation.Id}", created);
            })
            .RequirePermission(Permissions.IntelligenceRun).Produces<RiskSimulationDto>(StatusCodes.Status201Created);

        g.MapGet("/simulations", (int? page, int? pageSize, RiskSimulationService s, CancellationToken ct) => s.ListAsync(page, pageSize, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<PagedResult<RiskSimulationSummaryDto>>();

        g.MapGet("/simulations/{id:guid}", (Guid id, RiskSimulationService s, CancellationToken ct) => s.GetAsync(id, ct))
            .RequirePermission(Permissions.IntelligenceRead).Produces<RiskSimulationDto>();
    }
}

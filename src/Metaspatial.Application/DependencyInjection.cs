using FluentValidation;
using Metaspatial.Application.Access;
using Metaspatial.Application.Admin;
using Metaspatial.Application.Directives;
using Metaspatial.Application.Proposals;
using Metaspatial.Application.Scenarios;
using Metaspatial.Application.Inventory;
using Metaspatial.Application.Network;
using Metaspatial.Application.Operations;
using Metaspatial.Application.Overview;
using Metaspatial.Application.Simulation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Metaspatial.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<AccessService>();
        services.AddScoped<NetworkQueries>();
        services.AddScoped<InventoryQueries>();
        services.AddScoped<OverviewQueries>();
        services.AddScoped<AdminService>();
        services.AddScoped<SimulationEngine>();
        services.AddScoped<SimulationBaselines>();
        services.AddScoped<SimulationService>();
        services.AddSingleton<SimulationLocks>();
        services.AddScoped<DirectiveService>();
        services.AddSingleton<AiReadingCache>();
        services.TryAddSingleton<IDirectiveAssistant, DisabledDirectiveAssistant>();
        services.TryAddSingleton<Knowledge.ICopilotWriter, Knowledge.DisabledCopilotWriter>();
        services.AddScoped<DirectiveExecutor>();
        services.AddScoped<WorkforceOptimiser>();
        services.AddScoped<ProposalExecutor>();
        services.AddScoped<ProposalService>();
        services.AddScoped<DisruptionService>();
        services.AddScoped<CheckpointService>();
        services.AddScoped<ScenarioService>();
        services.AddScoped<ProcurementService>();
        services.AddScoped<LogisticsService>();
        services.AddScoped<TrackingService>();
        services.AddScoped<FinanceService>();
        services.AddScoped<WorkspaceClock>();
        services.AddScoped<Inventory.StockLedger>();
        services.AddScoped<Inventory.StockLedgerService>();
        services.AddScoped<Inventory.StockImporter>();
        services.AddScoped<MasterData.MasterDataService>();
        services.AddScoped<MasterData.MasterDataImporter>();
        services.TryAddSingleton<Intelligence.IMlService, Intelligence.DisabledMlService>();
        services.AddScoped<Intelligence.ForecastService>();
        services.AddScoped<Intelligence.OptimizationService>();
        services.AddScoped<Intelligence.RiskSimulationService>();
        services.AddScoped<Knowledge.KnowledgeService>();
        services.AddScoped<Governance.GovernanceService>();
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);
        return services;
    }
}

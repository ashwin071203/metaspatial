// Mirrors Metaspatial.Domain.Access.Permissions. The UI uses these only to shape navigation and
// actions; every request is authorized again by the backend.
export const P = {
  overviewRead: 'overview.read',
  networkRead: 'network.read',
  inventoryRead: 'inventory.read',
  inventoryPropose: 'inventory.propose',
  procurementRead: 'procurement.read',
  procurementManage: 'procurement.manage',
  logisticsRead: 'logistics.read',
  logisticsManage: 'logistics.manage',
  financeRead: 'finance.read',
  simulationRun: 'simulation.run',
  directivesSubmit: 'directives.submit',
  agentsRead: 'agents.read',
  approvalsDecide: 'approvals.decide',
  membersRead: 'members.read',
  membersManage: 'members.manage',
  rolesManage: 'roles.manage',
  auditRead: 'audit.read',
  inventoryRecord: 'inventory.record',
  masterDataManage: 'masterdata.manage',
  intelligenceRead: 'intelligence.read',
  intelligenceRun: 'intelligence.run',
  knowledgeRead: 'knowledge.read',
  knowledgeManage: 'knowledge.manage',
} as const
export type PermissionKey = (typeof P)[keyof typeof P]

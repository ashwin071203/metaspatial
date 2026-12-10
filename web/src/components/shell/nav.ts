import { BookOpenText, Boxes, BrainCircuit, Calculator, ClipboardCheck, Dices, Database, FlaskConical, Globe2, IndianRupee, LayoutDashboard, ScrollText, ShieldCheck, ShoppingCart, Sparkles, Truck, type LucideIcon } from 'lucide-react'
import { P } from '@/lib/permissions'

/** simulatedOnly: the module still runs on the simulation engine, so live workspaces do not show it yet. */
export interface NavItem { to: string; label: string; icon: LucideIcon; permission: string; description: string; simulatedOnly?: boolean }
export interface NavSection { label: string; items: NavItem[] }

/** Only modules that are implemented end-to-end appear here. */
export const NAV: NavSection[] = [
  {
    label: 'Operate',
    items: [
      { to: 'twin', label: 'Operations Twin', icon: Globe2, permission: P.networkRead, description: 'Live 3D network and warehouses' },
      { to: 'overview', label: 'Executive Overview', icon: LayoutDashboard, permission: P.overviewRead, description: 'KPIs and how they are calculated' },
      { to: 'command', label: 'Command', icon: Sparkles, permission: P.agentsRead, description: 'Directives to the AI workforce and their plans' },
      { to: 'approvals', label: 'Approvals', icon: ClipboardCheck, permission: P.agentsRead, description: 'Proposals routed by approval limit, and their execution' },
      { to: 'scenarios', label: 'Scenario Studio', icon: FlaskConical, permission: P.networkRead, description: 'What-ifs, checkpoints and live disruptions' },
      { to: 'intelligence', label: 'Demand Intelligence', icon: BrainCircuit, permission: P.intelligenceRead, description: 'Backtested forecasts, stock-out risk and replenishment' },
      { to: 'optimization', label: 'Optimization Center', icon: Calculator, permission: P.intelligenceRead, description: 'Solver-optimised transfers, purchasing and truck plans' },
      { to: 'simulation', label: 'Risk Simulation', icon: Dices, permission: P.intelligenceRead, description: 'Monte Carlo stock-out risk, as is and with a plan' },
      { to: 'copilot', label: 'Knowledge Copilot', icon: BookOpenText, permission: P.knowledgeRead, description: 'Cited answers from your own documents' },
    ],
  },
  {
    label: 'Records',
    items: [
      { to: 'inventory', label: 'Inventory', icon: Boxes, permission: P.inventoryRead, description: 'Stock, cover and replenishment policy' },
      { to: 'procurement', label: 'Procurement', icon: ShoppingCart, permission: P.procurementRead, description: 'Suppliers, RFQs, quotes and purchase orders' },
      { to: 'logistics', label: 'Logistics', icon: Truck, permission: P.logisticsRead, description: 'Fleet, lanes, shipments and dispatch' },
      { to: 'finance', label: 'Finance', icon: IndianRupee, permission: P.financeRead, description: 'Spend, landed cost, transport and lost margin' },
    ],
  },
  {
    label: 'Setup',
    items: [
      { to: 'master-data', label: 'Master data', icon: Database, permission: P.networkRead, description: 'Sites, lanes, fleet, products, suppliers and stock policies' },
    ],
  },
  {
    label: 'Govern',
    items: [
      { to: 'admin', label: 'Members & Roles', icon: ShieldCheck, permission: P.membersRead, description: 'People, roles and permissions' },
      { to: 'audit', label: 'Audit Trail', icon: ScrollText, permission: P.auditRead, description: 'Every security and business event' },
    ],
  },
]

export const findNav = (segment: string) => NAV.flatMap(s => s.items).find(i => i.to === segment)

import { healthColor } from './geo'

/** Predicted stock-out probability → status band. The band is also written as text (2D label, banner, tables), never colour alone. */
export const riskBand = (p: number) => (p >= 0.5 ? healthColor.critical : p >= 0.2 ? healthColor.warning : healthColor.healthy)
const pct = (p: number) => `${Math.round(p * 100)}%`
export const riskText = (r: { probability: number; withPlan: number | null }) =>
  r.withPlan === null ? pct(r.probability) : `${pct(r.probability)} → ${pct(r.withPlan)}`

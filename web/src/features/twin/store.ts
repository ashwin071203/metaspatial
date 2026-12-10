import { create } from 'zustand'

export type Selection =
  | { kind: 'warehouse'; id: string }
  | { kind: 'shipment'; id: string }
  | { kind: 'lane'; id: string }
  | { kind: 'zone'; id: string; warehouseId: string }
  | null

export interface Layers { labels: boolean; shipments: boolean; lanes: boolean; risk: boolean; proposals: boolean }

/** A plan drawn over the twin: a directive's recommendation or a proposal awaiting (or past) its decision. */
export interface PlanOverlay {
  workspaceId: string
  kind: 'recommendation' | 'proposal'
  /** Directive or proposal id; a pending proposal shown here is not also drawn as a ghost. */
  sourceId: string
  number: string
  headline: string
  /** Workspace-relative route back to the source, e.g. `command?d=…`. */
  link: string
  warehouseIds: string[]
  moves: { fromId: string; toId: string; trucks: number; units: number }[]
}

interface TwinState {
  view: '3d' | '2d'
  /** 'network' shows the region; 'warehouse' shows the interior of `interiorId`. */
  mode: 'network' | 'warehouse'
  interiorId: string | null
  selection: Selection
  hovered: string | null
  layers: Layers
  cameraNonce: number
  plan: PlanOverlay | null
  setView: (v: '3d' | '2d') => void
  select: (s: Selection) => void
  hover: (id: string | null) => void
  enterWarehouse: (id: string) => void
  exitWarehouse: () => void
  toggleLayer: (k: keyof Layers) => void
  resetCamera: () => void
  showPlan: (p: PlanOverlay | null) => void
}

const prefersReducedPower = typeof window !== 'undefined' && window.matchMedia?.('(max-width: 640px)').matches

export const useTwin = create<TwinState>(set => ({
  view: prefersReducedPower ? '2d' : '3d',
  mode: 'network',
  interiorId: null,
  selection: null,
  hovered: null,
  layers: { labels: true, shipments: true, lanes: true, risk: true, proposals: true },
  cameraNonce: 0,
  plan: null,
  setView: view => set({ view, mode: 'network', interiorId: null }),
  select: selection => set({ selection }),
  hover: hovered => set({ hovered }),
  enterWarehouse: id => set({ mode: 'warehouse', interiorId: id, selection: { kind: 'warehouse', id } }),
  exitWarehouse: () => set(s => ({ mode: 'network', interiorId: null, selection: s.interiorId ? { kind: 'warehouse', id: s.interiorId } : null })),
  toggleLayer: k => set(s => ({ layers: { ...s.layers, [k]: !s.layers[k] } })),
  resetCamera: () => set(s => ({ selection: null, cameraNonce: s.cameraNonce + 1 })),
  showPlan: plan => set(s => ({ plan, mode: 'network', interiorId: null, selection: null, cameraNonce: s.cameraNonce + 1 })),
}))

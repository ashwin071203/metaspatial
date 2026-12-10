import { createContext, useContext, type ReactNode } from 'react'
import type { WorkspaceContext } from '@/lib/types'

interface WorkspaceValue { ctx: WorkspaceContext; can: (permission: string) => boolean }
const Ctx = createContext<WorkspaceValue | null>(null)

export function WorkspaceProvider({ ctx, children }: { ctx: WorkspaceContext; children: ReactNode }) {
  const set = new Set(ctx.permissions)
  return <Ctx.Provider value={{ ctx, can: p => set.has(p) }}>{children}</Ctx.Provider>
}

export function useWorkspace() {
  const v = useContext(Ctx)
  if (!v) throw new Error('useWorkspace must be used inside a workspace route')
  return v
}

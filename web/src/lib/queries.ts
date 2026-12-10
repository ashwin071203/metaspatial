import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ApiError, ws } from './api'
import type { AuditEvent, InventoryRow, Me, Member, NetworkSnapshot, Overview, Paged, Permission, Role, WarehouseDetail, WorkspaceContext } from './types'

export const keys = {
  me: ['me'] as const,
  context: (w: string) => ['ws', w, 'context'] as const,
  network: (w: string) => ['ws', w, 'network'] as const,
  warehouse: (w: string, id: string) => ['ws', w, 'warehouse', id] as const,
  overview: (w: string) => ['ws', w, 'overview'] as const,
  inventory: (w: string, q: Record<string, string>) => ['ws', w, 'inventory', q] as const,
  members: (w: string) => ['ws', w, 'members'] as const,
  roles: (w: string) => ['ws', w, 'roles'] as const,
  permissions: (w: string) => ['ws', w, 'permissions'] as const,
  audit: (w: string, q: Record<string, string>) => ['ws', w, 'audit', q] as const,
}

export function useMe() {
  return useQuery({
    queryKey: keys.me,
    queryFn: async () => {
      try { return await api<Me>('/auth/me') } catch (e) {
        if (e instanceof ApiError && e.status === 401) return null
        throw e
      }
    },
    staleTime: 5 * 60_000,
  })
}

export const useWorkspaceContext = (w: string) =>
  useQuery({ queryKey: keys.context(w), queryFn: () => api<WorkspaceContext>(ws(w, '/context')), staleTime: 60_000 })

export const useNetwork = (w: string, enabled = true) =>
  useQuery({ queryKey: keys.network(w), queryFn: () => api<NetworkSnapshot>(ws(w, '/network')), enabled, staleTime: 15_000 })

export const useWarehouse = (w: string, id: string | null) =>
  useQuery({ queryKey: keys.warehouse(w, id ?? ''), queryFn: () => api<WarehouseDetail>(ws(w, `/warehouses/${id}`)), enabled: !!id, staleTime: 15_000 })

export const useOverview = (w: string, enabled = true) =>
  useQuery({ queryKey: keys.overview(w), queryFn: () => api<Overview>(ws(w, '/overview')), enabled, staleTime: 15_000 })

const qs = (q: Record<string, string>) => {
  const p = new URLSearchParams(Object.entries(q).filter(([, v]) => v !== ''))
  const s = p.toString()
  return s ? `?${s}` : ''
}

export const useInventory = (w: string, q: Record<string, string>) =>
  useQuery({ queryKey: keys.inventory(w, q), queryFn: () => api<Paged<InventoryRow>>(ws(w, `/inventory${qs(q)}`)), placeholderData: keepPreviousData })

export const useMembers = (w: string) => useQuery({ queryKey: keys.members(w), queryFn: () => api<Member[]>(ws(w, '/admin/members')) })
export const useRoles = (w: string) => useQuery({ queryKey: keys.roles(w), queryFn: () => api<Role[]>(ws(w, '/admin/roles')) })
export const usePermissionCatalog = (w: string) =>
  useQuery({ queryKey: keys.permissions(w), queryFn: () => api<Permission[]>(ws(w, '/admin/permissions')), staleTime: Infinity })
export const useAudit = (w: string, q: Record<string, string>) =>
  useQuery({ queryKey: keys.audit(w, q), queryFn: () => api<Paged<AuditEvent>>(ws(w, `/audit${qs(q)}`)), placeholderData: keepPreviousData })

export function useAssignRole(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: ({ memberId, roleId }: { memberId: string; roleId: string }) =>
      api<Member>(ws(w, `/admin/members/${memberId}/role`), { method: 'PUT', json: { roleId } }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: keys.members(w) })
      qc.invalidateQueries({ queryKey: keys.roles(w) })
      qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] })
    },
  })
}

export function useUpdateRole(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: ({ roleId, permissions, approvalLimit }: { roleId: string; permissions: string[]; approvalLimit: number }) =>
      api<Role>(ws(w, `/admin/roles/${roleId}`), { method: 'PUT', json: { permissions, approvalLimit } }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: keys.roles(w) })
      qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] })
    },
  })
}

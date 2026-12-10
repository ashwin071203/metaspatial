import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import { keys } from '@/lib/queries'
import type { Invitation, InvitationLink, InvitationPreview, Me, PasswordResetLink, SystemStatus } from '@/lib/types'

/** Whether this installation still needs first-run setup, and whether the opt-in demo accounts exist. */
export const useSystemStatus = () =>
  useQuery({ queryKey: ['system-status'], queryFn: () => api<SystemStatus>('/system/status'), staleTime: 60_000 })

function useSignedIn() {
  const qc = useQueryClient()
  return (me: Me) => {
    qc.setQueryData(keys.me, me)
    qc.invalidateQueries({ queryKey: ['system-status'] })
  }
}

export interface SetupInput {
  setupCode: string; organizationName: string; workspaceName?: string; adminName: string; adminEmail: string; adminPassword: string
}

export function useSetup() {
  const signedIn = useSignedIn()
  return useMutation({ mutationFn: (v: SetupInput) => api<Me>('/system/setup', { method: 'POST', json: v }), onSuccess: signedIn, meta: { silent: true } })
}

export const useInvitationPreview = (token: string) =>
  useQuery({ queryKey: ['invitation', token], queryFn: () => api<InvitationPreview>(`/auth/invitations/${encodeURIComponent(token)}`), retry: false })

export function useAcceptInvitation() {
  const signedIn = useSignedIn()
  return useMutation({
    mutationFn: (v: { token: string; password: string }) => api<Me>('/auth/invitations/accept', { method: 'POST', json: v }),
    onSuccess: signedIn,
    meta: { silent: true },
  })
}

export const useResetPassword = () =>
  useMutation({
    mutationFn: (v: { userId: string; token: string; newPassword: string }) => api<void>('/auth/password/reset', { method: 'POST', json: v }),
    meta: { silent: true },
  })

export const useChangePassword = () =>
  useMutation({
    mutationFn: (v: { currentPassword: string; newPassword: string }) => api<void>('/auth/password/change', { method: 'POST', json: v }),
    meta: { silent: true },
  })

// ── Administrators: invitations, resets, removal ──────────────────────────────────────────────────────

const invitationsKey = (w: string) => ['ws', w, 'invitations'] as const

export const useInvitations = (w: string, enabled: boolean) =>
  useQuery({ queryKey: invitationsKey(w), queryFn: () => api<Invitation[]>(ws(w, '/admin/invitations')), enabled })

function useAdminMutation<V, R>(w: string, fn: (v: V) => Promise<R>) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: fn,
    onSuccess: async () => {
      // A first load still in flight would otherwise be reused by invalidation and return the list from before
      // this change, so cancel it and fetch again.
      const changed = [invitationsKey(w), keys.members(w), keys.roles(w), ['ws', w, 'audit']]
      await Promise.all(changed.map(queryKey => qc.cancelQueries({ queryKey })))
      changed.forEach(queryKey => qc.invalidateQueries({ queryKey }))
    },
  })
}

export const useInvite = (w: string) =>
  useAdminMutation(w, (v: { email: string; displayName: string; roleId: string }) =>
    api<InvitationLink>(ws(w, '/admin/invitations'), { method: 'POST', json: v }))
export const useRenewInvitation = (w: string) =>
  useAdminMutation(w, (id: string) => api<InvitationLink>(ws(w, `/admin/invitations/${id}/renew`), { method: 'POST' }))
export const useRevokeInvitation = (w: string) =>
  useAdminMutation(w, (id: string) => api<void>(ws(w, `/admin/invitations/${id}`), { method: 'DELETE' }))
export const useRemoveMember = (w: string) =>
  useAdminMutation(w, (memberId: string) => api<void>(ws(w, `/admin/members/${memberId}`), { method: 'DELETE' }))
export const useResetLink = (w: string) =>
  useAdminMutation(w, (memberId: string) => api<PasswordResetLink>(ws(w, `/admin/members/${memberId}/password-reset-link`), { method: 'POST' }))

/** Server rules (ASP.NET Identity): at least 10 characters with upper and lower case letters, a digit and a symbol. */
export function passwordProblem(p: string): string | null {
  if (p.length < 10) return 'At least 10 characters.'
  if (!/[a-z]/.test(p) || !/[A-Z]/.test(p)) return 'Use upper and lower case letters.'
  if (!/\d/.test(p)) return 'Include a digit.'
  if (!/[^a-zA-Z0-9]/.test(p)) return 'Include a symbol, such as ! or #.'
  return null
}
export const passwordReady = (value: string) => !passwordProblem(value)

/** Accepts a full invitation link (…/invite/<token>) or the token on its own. */
export function invitationToken(input: string): string | null {
  const v = input.trim()
  if (!v) return null
  const fromLink = /\/invite\/([^/?#\s]+)/.exec(v)?.[1]
  const token = fromLink ?? (/^[A-Za-z0-9_-]{16,}$/.test(v) ? v : null)
  return token ? decodeURIComponent(token) : null
}

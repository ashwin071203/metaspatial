import { useEffect, useState } from 'react'
import { keepPreviousData, useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'
import type { AssistantStatus, DirectiveDetail, DirectiveInterpretation, DirectiveSummary } from '@/lib/types'

export const directiveKeys = {
  list: (w: string) => ['ws', w, 'directives'] as const,
  detail: (w: string, id: string) => ['ws', w, 'directive', id] as const,
  parse: (w: string, text: string) => ['ws', w, 'directive-parse', text] as const,
  assistant: (w: string) => ['ws', w, 'directive-assistant'] as const,
}

const isOpen = (s: DirectiveSummary['status']) => s === 'Queued' || s === 'Running'

export const useDirectives = (w: string) =>
  useQuery({ queryKey: directiveKeys.list(w), queryFn: () => api<DirectiveSummary[]>(ws(w, '/directives?limit=50')), staleTime: 30_000 })

/**
 * A directive's full record. Progress normally arrives over the workspace hub; while a run is open the query
 * also polls slowly so the view still completes if the live connection drops.
 */
export const useDirective = (w: string, id: string | null) =>
  useQuery({
    queryKey: directiveKeys.detail(w, id ?? ''),
    queryFn: () => api<DirectiveDetail>(ws(w, `/directives/${id}`)),
    enabled: !!id,
    refetchInterval: q => (q.state.data && isOpen(q.state.data.directive.status) ? 4000 : false),
  })

/** Live preview of how the text will be understood; debounced so it runs once typing pauses. */
export function useInterpretation(w: string, text: string, enabled: boolean) {
  const [debounced, setDebounced] = useState(text)
  useEffect(() => {
    const t = setTimeout(() => setDebounced(text), 300)
    return () => clearTimeout(t)
  }, [text])
  const trimmed = debounced.trim()
  const q = useQuery({
    queryKey: directiveKeys.parse(w, trimmed),
    queryFn: () => api<DirectiveInterpretation>(ws(w, '/directives/parse'), { method: 'POST', json: { text: trimmed } }),
    enabled: enabled && trimmed.length > 0,
    staleTime: Infinity,
    placeholderData: keepPreviousData,
  })
  return { ...q, settled: debounced === text }
}

export function useSubmitDirective(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (v: { text: string; useAi?: boolean }) =>
      api<DirectiveDetail>(ws(w, '/directives'), { method: 'POST', json: { text: v.text, useAi: v.useAi ?? false } }),
    onSuccess: d => {
      // Seed the record, then confirm it: the run may already have progressed past the 202 response.
      qc.setQueryData(directiveKeys.detail(w, d.directive.id), d)
      void qc.invalidateQueries({ queryKey: directiveKeys.detail(w, d.directive.id) })
      upsertSummary(qc, w, d.directive)
      qc.invalidateQueries({ queryKey: ['ws', w, 'audit'] })
    },
  })
}

const RANK: Record<DirectiveSummary['status'], number> = { Queued: 0, Running: 1, Completed: 2, Failed: 2 }
/** Pushes and responses can arrive out of order (a fast run can finish before its 202 response lands); never move backwards. */
export const isNewer = (next: DirectiveSummary, current: DirectiveSummary) =>
  RANK[next.status] > RANK[current.status] || (RANK[next.status] === RANK[current.status] && next.tasksDone >= current.tasksDone)

function upsertSummary(qc: QueryClient, w: string, s: DirectiveSummary) {
  qc.setQueryData<DirectiveSummary[]>(directiveKeys.list(w), list => {
    if (!list) return list
    const i = list.findIndex(x => x.id === s.id)
    if (i < 0) return [s, ...list]
    if (!isNewer(s, list[i])) return list
    const next = list.slice()
    next[i] = s
    return next
  })
}

/** Applies a progress push from the workspace hub: the list updates in place, the record refetches if it is open. */
export function applyDirectiveUpdate(qc: QueryClient, w: string, s: DirectiveSummary) {
  upsertSummary(qc, w, s)
  void qc.invalidateQueries({ queryKey: directiveKeys.detail(w, s.id) })
}

/** Whether the server has an AI model configured for reading directives (it is off until an API key is set). */
export const useAssistantStatus = (w: string) =>
  useQuery({ queryKey: directiveKeys.assistant(w), queryFn: () => api<AssistantStatus>(ws(w, '/directives/assistant')), staleTime: 5 * 60_000 })

/**
 * Asks the server to read the text with the AI model. The answer is validated against the workspace catalogue before it
 * comes back; if the model is unavailable the server returns its built-in reading with a note saying why.
 */
export const useAiReading = (w: string) =>
  useMutation({
    mutationFn: (text: string) => api<DirectiveInterpretation>(ws(w, '/directives/interpret'), { method: 'POST', json: { text } }),
  })

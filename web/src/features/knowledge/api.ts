import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, ws } from '@/lib/api'

// ── Types (mirror Metaspatial.Contracts.Knowledge) ──────────────────────────────────────────────────────

export interface KnowledgeDocument {
  id: string; number: string; title: string; fileName: string; kind: string; sizeBytes: number; characters: number; chunkCount: number
  flaggedChunks: number; allowedRoleKeys: string[]; warnings: string[]; embeddingModel: string; uploadedBy: string; createdAt: string
}
export interface Passage { index: number; page: number | null; start: number; end: number; text: string; injectionSignal: string | null }
export interface KnowledgeDocumentDetail { document: KnowledgeDocument; passages: Passage[]; passagesTotal: number }
export interface Citation {
  number: number; documentId: string; documentNumber: string; documentTitle: string; chunkIndex: number; page: number | null; start: number; end: number
  text: string; lexicalRank: number | null; semanticSimilarity: number | null; rerankScore: number | null; citedInAnswer: boolean
  withheldFromModel: boolean; injectionSignal: string | null
}
export type AskMode = 'generated' | 'extractive' | 'none'
export interface AskResponse {
  id: string; question: string; mode: AskMode; answered: boolean; answer: string | null; model: string | null; citations: Citation[]
  retrieval: string; notes: string[]; documentsSearched: number; elapsedMs: number; createdAt: string
}
export interface QuerySummary { id: string; question: string; mode: AskMode; answered: boolean; citations: number; askedBy: string; createdAt: string }
interface Paged<T> { items: T[]; page: number; pageSize: number; total: number }

const root = (w: string) => ['ws', w, 'knowledge'] as const
export const knowledgeKeys = {
  documents: (w: string) => [...root(w), 'documents'] as const,
  document: (w: string, id: string) => [...root(w), 'documents', id] as const,
  questions: (w: string) => [...root(w), 'questions'] as const,
}

export const useDocuments = (w: string) =>
  useQuery({ queryKey: knowledgeKeys.documents(w), queryFn: () => api<KnowledgeDocument[]>(ws(w, '/knowledge/documents')) })

export const useDocument = (w: string, id: string | null) =>
  useQuery({ queryKey: knowledgeKeys.document(w, id ?? ''), queryFn: () => api<KnowledgeDocumentDetail>(ws(w, `/knowledge/documents/${id}`)), enabled: !!id })

export const useQuestions = (w: string) =>
  useQuery({ queryKey: knowledgeKeys.questions(w), queryFn: () => api<Paged<QuerySummary>>(ws(w, '/knowledge/questions?pageSize=15')) })

export function useUpload(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: ({ file, title, roles }: { file: File; title: string; roles: string[] }) => {
      const form = new FormData()
      form.append('file', file)
      if (title.trim()) form.append('title', title.trim())
      if (roles.length) form.append('roles', roles.join(','))
      return api<KnowledgeDocument>(ws(w, '/knowledge/documents'), { method: 'POST', body: form })
    },
    onSuccess: () => qc.invalidateQueries({ queryKey: knowledgeKeys.documents(w) }),
  })
}

export function useRestrict(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: ({ id, roleKeys }: { id: string; roleKeys: string[] }) =>
      api<KnowledgeDocument>(ws(w, `/knowledge/documents/${id}/access`), { method: 'PUT', json: { roleKeys } }),
    onSuccess: () => qc.invalidateQueries({ queryKey: root(w) }),
  })
}

export function useDeleteDocument(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (id: string) => api<void>(ws(w, `/knowledge/documents/${id}`), { method: 'DELETE' }),
    onSuccess: () => qc.invalidateQueries({ queryKey: knowledgeKeys.documents(w) }),
  })
}

export function useAsk(w: string) {
  const qc = useQueryClient()
  return useMutation({
    mutationFn: (question: string) => api<AskResponse>(ws(w, '/knowledge/ask'), { method: 'POST', json: { question } }),
    onSuccess: () => qc.invalidateQueries({ queryKey: knowledgeKeys.questions(w) }),
  })
}

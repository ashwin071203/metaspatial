export interface Problem { title?: string; status?: number; detail?: string; errors?: Record<string, string[]>; requiredPermissions?: string[] }

export class ApiError extends Error {
  readonly status: number
  readonly problem: Problem
  constructor(status: number, problem: Problem) {
    super(problem.title ?? `Request failed (${status})`)
    this.status = status
    this.problem = problem
  }
}

type Listener = () => void
const unauthorizedListeners = new Set<Listener>()
/** Notified when the server reports the session has expired. */
export function onUnauthorized(fn: Listener) {
  unauthorizedListeners.add(fn)
  return () => { unauthorizedListeners.delete(fn) }
}

/** The request never got a response: the server is down or the network dropped. */
export class NetworkError extends Error {
  constructor(cause: unknown) {
    super('Cannot reach the METASPATIAL server. Check that the API is running.', { cause })
  }
}

export async function api<T>(path: string, init: RequestInit & { json?: unknown } = {}): Promise<T> {
  const { json, headers, ...rest } = init
  const res = await fetch(`/api/v1${path}`, {
    credentials: 'same-origin',
    ...rest,
    headers: {
      Accept: 'application/json',
      // Required by the API's CSRF defence for state-changing calls.
      'X-Metaspatial-Client': 'web',
      ...(json !== undefined ? { 'Content-Type': 'application/json' } : {}),
      ...headers,
    },
    body: json !== undefined ? JSON.stringify(json) : rest.body,
  }).catch(e => {
    if (e instanceof DOMException && e.name === 'AbortError') throw e
    throw new NetworkError(e)
  })

  if (res.status === 204) return undefined as T
  const text = await res.text()
  const body = text ? safeJson(text) : undefined

  if (!res.ok) {
    // A 401 on a session probe or sign-in attempt is expected, not an expired session.
    if (res.status === 401 && !path.startsWith('/auth/')) unauthorizedListeners.forEach(l => l())
    throw new ApiError(res.status, (body as Problem) ?? { title: res.statusText })
  }
  return body as T
}

function safeJson(text: string): unknown {
  try { return JSON.parse(text) } catch { return { title: 'Unexpected response from server.' } }
}

export const ws = (workspaceId: string, path: string) => `/workspaces/${workspaceId}${path}`

export function errorMessage(err: unknown): string {
  if (err instanceof ApiError) {
    const fieldErrors = err.problem.errors ? Object.values(err.problem.errors).flat() : []
    return fieldErrors.length ? fieldErrors.join(' ') : err.message
  }
  return err instanceof Error ? err.message : 'Something went wrong.'
}

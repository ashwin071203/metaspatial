import { request, type FullConfig } from '@playwright/test'

/**
 * The E2E suite runs against the shared dev database. Before and after the run, pause the demo simulation and
 * reset it to its baseline so every spec starts from the same seeded state (and a failed run cannot leave the clock running).
 */
export default async function resetSimulation(config: FullConfig) {
  const baseURL = config.projects[0].use.baseURL!
  const ctx = await request.newContext({ baseURL, extraHTTPHeaders: { 'X-Metaspatial-Client': 'e2e' } })
  try {
    const login = await ctx.post('/api/v1/auth/login', { data: { email: 'planner@southern.example', password: process.env.DEMO_PASSWORD } })
    if (!login.ok()) throw new Error(`E2E setup could not sign in (${login.status()}). Is the API running with the demo seed?`)
    const me = await (await ctx.get('/api/v1/auth/me')).json()
    for (const m of me.memberships as { workspaceId: string }[]) {
      const res = await ctx.post(`/api/v1/workspaces/${m.workspaceId}/simulation/control`, { data: { action: 'reset' } })
      if (!res.ok()) throw new Error(`E2E setup could not reset the simulation (${res.status()}).`)
      // Speed is a persistent preference that reset deliberately keeps; restore the default too.
      await ctx.post(`/api/v1/workspaces/${m.workspaceId}/simulation/control`, { data: { action: 'speed', speed: 600 } })
    }
  } finally {
    await ctx.dispose()
  }
}

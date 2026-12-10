import { expect, request, test, type APIRequestContext } from '@playwright/test'
import { login, SHOTS } from './helpers'

/** Runs a directive as the director through the API, so the spec starts from a completed plan. */
async function completedDirective(baseURL: string, text: string) {
  const api: APIRequestContext = await request.newContext({ baseURL, extraHTTPHeaders: { 'X-Metaspatial-Client': 'e2e' } })
  try {
    expect((await api.post('/api/v1/auth/login', { data: { email: 'director@southern.example', password: process.env.DEMO_PASSWORD } })).ok()).toBe(true)
    const me = await (await api.get('/api/v1/auth/me')).json()
    const ws = me.memberships[0].workspaceId as string
    const created = await (await api.post(`/api/v1/workspaces/${ws}/directives`, { data: { text } })).json()
    const id = created.directive.id as string
    await expect.poll(async () => (await (await api.get(`/api/v1/workspaces/${ws}/directives/${id}`)).json()).directive.status, { timeout: 20_000 })
      .toBe('Completed')
    return { ws, id }
  } finally {
    await api.dispose()
  }
}

test('planner proposes, logistics manager previews the ghost and approves, and the plan runs in the simulation', async ({ browser, baseURL }) => {
  const { ws, id } = await completedDirective(baseURL!, 'Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh')

  // ── Planner puts the expedite option forward ─────────────────────────────────────────────────────────
  const plannerCtx = await browser.newContext()
  const planner = await plannerCtx.newPage()
  await login(planner, 'planner@southern.example')
  await planner.goto(`/w/${ws}/command?d=${id}`)
  const card = planner.locator('main').locator('div').filter({ has: planner.getByText('Dispatch dedicated trucks now', { exact: true }) })
    .filter({ has: planner.getByRole('button', { name: 'Propose' }) }).last()
  await card.getByRole('button', { name: 'Propose' }).click()
  await planner.getByLabel(/Note to the approver/).fill('Coimbatore runs short within days.')
  await planner.getByRole('button', { name: /Send for approval/ }).click()

  await expect(planner).toHaveURL(/\/approvals\?p=/)
  await expect(planner.getByRole('heading', { name: 'Approvals', level: 1 })).toBeVisible()
  const number = (await planner.locator('main [class*=detailTitle] .mono').first().textContent())!.trim()
  expect(number).toMatch(/^PRP-\d{4}$/)
  await expect(planner.getByText('Awaiting decision').first()).toBeVisible()
  // The proposer can never decide their own proposal, but can withdraw it.
  await expect(planner.getByRole('button', { name: /^Approve/ })).toHaveCount(0)
  await expect(planner.getByRole('button', { name: 'Withdraw' })).toBeVisible()
  await expect(planner.getByText('Competing plans')).toBeVisible()
  await planner.screenshot({ path: `${SHOTS}/30-proposal-pending.png`, fullPage: true })
  await plannerCtx.close()

  // ── Logistics manager sees it waiting, previews it as a ghost on the twin, then approves ───────────────
  const approverCtx = await browser.newContext()
  const page = await approverCtx.newPage()
  await login(page, 'logistics@southern.example')
  await expect(page.getByLabel(/awaiting your decision/)).toBeVisible()

  await page.goto(`/w/${ws}/twin`)
  const legend = page.getByRole('note', { name: 'Pending proposals on the map' })
  await expect(legend.getByText(number)).toBeVisible()
  await page.waitForTimeout(1200)
  await page.screenshot({ path: `${SHOTS}/31-proposal-ghosts.png` })

  await legend.getByRole('link', { name: new RegExp(number) }).click()
  await expect(page).toHaveURL(/\/approvals\?p=/)
  await expect(page.getByText('Coimbatore runs short within days.')).toBeVisible()
  await expect(page.getByText('Logistics Manager').first()).toBeVisible()

  // Rejecting needs a reason; approving does not.
  await expect(page.getByRole('button', { name: 'Reject' })).toBeDisabled()
  await page.getByLabel('Decision comment').fill('Go ahead.')
  await page.getByRole('button', { name: /^Approve/ }).click()

  await expect(page.getByText('Approved · executed').first()).toBeVisible({ timeout: 15_000 })
  await expect(page.getByText('Shipments created')).toBeVisible()
  await expect(page.getByText('CBE-DC').first()).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/32-proposal-executed.png`, fullPage: true })

  // Once decided it is no longer a ghost.
  await page.goto(`/w/${ws}/twin`)
  await expect(page.getByRole('note', { name: 'Pending proposals on the map' }).getByText(number)).toHaveCount(0)
  await approverCtx.close()
})

test('a viewer can read approvals but is told why they cannot decide', async ({ page }) => {
  await login(page, 'viewer@southern.example')
  await page.getByRole('link', { name: 'Approvals' }).click()
  await expect(page.getByRole('heading', { name: 'Approvals', level: 1 })).toBeVisible()
  await expect(page.getByText("Can't decide")).toBeVisible()
})

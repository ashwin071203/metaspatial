import { expect, request, test } from '@playwright/test'
import { login, SHOTS } from './helpers'

async function resetLive(baseURL: string) {
  const api = await request.newContext({ baseURL, extraHTTPHeaders: { 'X-Metaspatial-Client': 'e2e' } })
  try {
    await api.post('/api/v1/auth/login', { data: { email: 'planner@southern.example', password: process.env.DEMO_PASSWORD } })
    const ws = (await (await api.get('/api/v1/auth/me')).json()).memberships[0].workspaceId as string
    await api.post(`/api/v1/workspaces/${ws}/simulation/control`, { data: { action: 'reset' } })
  } finally { await api.dispose() }
}

test('planner runs a what-if, compares the two worlds and injects it into the live simulation', async ({ page, baseURL }) => {
  try {
    await login(page, 'planner@southern.example')
    await page.getByRole('link', { name: /Scenario Studio/ }).first().click()
    // The studio's chunk (with three.js) can take a while on a cold dev server.
    await expect(page.getByRole('heading', { name: 'Scenario Studio', level: 1 })).toBeVisible({ timeout: 30_000 })

    await page.getByRole('group', { name: 'Presets' }).getByRole('button', { name: /Highway washout/ }).click()
    await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Highway washout')
    await expect(page.getByLabel('Lane', { exact: true })).not.toHaveValue('')
    await page.getByRole('button', { name: 'Run scenario' }).click()

    await expect(page).toHaveURL(/\/scenarios\?s=/)
    const main = page.locator('main')
    await expect(main.getByText(/^SCN-\d{4}$/).first()).toBeVisible()
    await expect(main.getByText('Lost sales', { exact: true }).first()).toBeVisible()
    await expect(main.getByText('Control · as is')).toBeVisible()
    await expect(main.getByText('Scenario', { exact: true }).first()).toBeVisible()
    await expect(main.locator('canvas')).toHaveCount(2)
    await expect(main.getByRole('img', { name: /Lost sales per day/ })).toBeVisible()
    await expect(main.getByRole('link', { name: 'CSV' })).toHaveAttribute('href', /\/scenarios\/[0-9a-f-]+\/report\.csv$/)

    // The scrubber drives both worlds and the site table.
    await main.getByRole('slider', { name: 'Day' }).fill('1')
    await expect(main.getByRole('heading', { name: 'Sites on day 1' })).toBeVisible()
    await page.screenshot({ path: `${SHOTS}/scenario-results.png`, fullPage: false })

    await main.getByRole('button', { name: 'Inject live' }).click()
    await main.getByRole('alertdialog').getByRole('button', { name: 'Inject live' }).click()
    await expect(page.getByText(/disruption injected into the live simulation/)).toBeVisible()
    const live = page.locator('section').filter({ has: page.getByRole('heading', { name: /Live disruptions/ }) })
    await expect(live.getByText(/Lane closure/)).toBeVisible()
    await expect(live.getByText(/Scheduled|Active/)).toBeVisible()
  } finally {
    await resetLive(baseURL!)
  }
})

test('a checkpoint can be saved, restored after confirmation, and deleted', async ({ page, baseURL }) => {
  try {
    await login(page, 'logistics@southern.example')
    const ws = page.url().match(/\/w\/([0-9a-f-]+)\//)![1]
    await page.goto(`/w/${ws}/scenarios`)
    const panel = page.locator('section').filter({ has: page.getByRole('heading', { name: 'Checkpoints' }) })
    await panel.getByLabel('Checkpoint name').fill('E2E start of shift')
    await panel.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByText(/Checkpoint saved at/)).toBeVisible()
    await expect(panel.getByText('E2E start of shift')).toBeVisible()

    const item = panel.locator('li').filter({ hasText: 'E2E start of shift' })
    await item.getByRole('button', { name: 'Restore' }).click()
    await item.getByRole('alertdialog').getByRole('button', { name: 'Restore' }).click()
    await expect(page.getByText('Live simulation rewound')).toBeVisible()

    await item.getByRole('button', { name: 'Delete E2E start of shift' }).click()
    await expect(panel.getByText('E2E start of shift')).toHaveCount(0)
  } finally {
    await resetLive(baseURL!)
  }
})

test('a viewer can read scenario results but cannot build or inject', async ({ page }) => {
  await login(page, 'viewer@southern.example')
  const ws = page.url().match(/\/w\/([0-9a-f-]+)\//)![1]
  await page.goto(`/w/${ws}/scenarios`)
  await expect(page.getByRole('heading', { name: 'Scenario Studio', level: 1 })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'New scenario' })).toHaveCount(0)
  await expect(page.getByLabel('Checkpoint name')).toHaveCount(0)
  // The planner's run from the first spec is visible read-only.
  await expect(page.locator('main').getByText(/^SCN-\d{4}$/).first()).toBeVisible()
  await expect(page.getByRole('button', { name: 'Inject live' })).toHaveCount(0)
})

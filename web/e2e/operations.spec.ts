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

test('procurement manager issues an RFQ, compares quotes and awards a purchase order', async ({ page, baseURL }) => {
  try {
    await login(page, 'procurement@southern.example')
    await page.getByRole('link', { name: /Procurement/ }).first().click()
    await expect(page.getByRole('heading', { name: 'Procurement', level: 1 })).toBeVisible()

    const form = page.getByRole('form', { name: 'New RFQ' })
    await expect(form.getByLabel('Product')).not.toHaveValue('')
    // A cheap SKU keeps the award inside the Procurement Manager's approval limit.
    const sku = await form.getByLabel('Product').locator('option', { hasText: 'AUD-KP-LITE' }).getAttribute('value')
    await form.getByLabel('Product').selectOption(sku!)
    await form.getByLabel('Units').fill('120')
    await form.getByLabel('Needed in (days)').fill('12')
    await form.getByRole('button', { name: 'Issue RFQ' }).click()

    const main = page.locator('main')
    await expect(main.getByRole('heading', { name: /^RFQ-\d{4}/ })).toBeVisible()
    await expect(main.getByText(/· recommended/)).toBeVisible()
    await page.screenshot({ path: `${SHOTS}/procurement-rfq.png`, fullPage: false })

    const recommended = main.locator('tr', { hasText: '· recommended' })
    await recommended.getByRole('button', { name: 'Award' }).click()
    await expect(main.getByText('Awarded', { exact: true }).first()).toBeVisible()
    await expect(main.getByText(/PO-\d{2}-\d{4}/).first()).toBeVisible()

    await page.getByRole('radio', { name: 'Suppliers' }).click()
    await expect(main.getByRole('heading', { name: 'Supplier scorecards' })).toBeVisible()
    await expect(main.getByText('Konkan Trade Imports')).toBeVisible()

    await page.getByRole('radio', { name: 'Purchase orders' }).click()
    await expect(main.locator('tr', { hasText: 'RFQ-' }).first()).toBeVisible()
  } finally { await resetLive(baseURL!) }
})

test('logistics manager plans and cancels a dispatch', async ({ page, baseURL }) => {
  try {
    await login(page, 'logistics@southern.example')
    await page.getByRole('link', { name: /^Logistics/ }).first().click()
    await expect(page.getByRole('heading', { name: 'Logistics', level: 1 })).toBeVisible()

    const form = page.getByRole('form', { name: 'Dispatch a truck' })
    await expect(form.getByLabel('Truck', { exact: true })).not.toHaveValue('')
    const product = form.getByLabel('Product line 1')
    await product.selectOption({ index: 1 })
    await form.getByLabel('Units for line 1').fill('5')
    await form.getByRole('button', { name: 'Plan shipment' }).click()

    const row = page.locator('tr', { hasText: 'Planned' }).filter({ has: page.getByRole('button', { name: /^Cancel SHP-/ }) }).first()
    await expect(row).toBeVisible()
    await page.screenshot({ path: `${SHOTS}/logistics.png`, fullPage: false })
    await row.getByRole('button', { name: /^Cancel SHP-/ }).click()
    await expect(page.locator('tr', { hasText: 'Cancelled' }).first()).toBeVisible()
  } finally { await resetLive(baseURL!) }
})

test('finance sees the money view; a viewer has no finance or dispatch', async ({ page }) => {
  await login(page, 'finance@southern.example')
  await page.getByRole('link', { name: /^Finance/ }).first().click()
  await expect(page.getByRole('heading', { name: 'Finance', level: 1 })).toBeVisible()
  await expect(page.getByText('Procurement spend', { exact: true })).toBeVisible()
  await expect(page.getByText('How these are calculated')).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/finance.png`, fullPage: false })
  await expect(page.getByRole('link', { name: /^Logistics/ }).first()).toBeVisible()

  await page.context().clearCookies()
  await login(page, 'viewer@southern.example')
  await expect(page.getByRole('link', { name: /^Finance/ })).toHaveCount(0)
  await page.getByRole('link', { name: /^Logistics/ }).first().click()
  await expect(page.getByText(/needs the logistics.manage permission/)).toBeVisible()
})

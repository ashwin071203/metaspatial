import { expect, test } from '@playwright/test'
import { login, SHOTS } from './helpers'

test('director submits a directive, follows the workforce run and shows the plan on the twin', async ({ page }) => {
  await login(page, 'director@southern.example')
  await page.getByRole('link', { name: 'Command' }).click()
  await expect(page.getByRole('heading', { name: 'Command', level: 1 })).toBeVisible()

  // The interpretation updates as the director types; nothing is submitted until they send it.
  const box = page.getByLabel('Directive')
  await box.fill('Prevent TV and smartphone stock-outs in Coimbatore over the next 7 days within ₹5 lakh')
  const composer = box.locator('xpath=..')
  await expect(composer.getByText('Prevent stock-outs', { exact: true })).toBeVisible()
  await expect(composer.getByText('Coimbatore (CBE-DC)')).toBeVisible()
  await expect(composer.getByText('Budget ₹5 L')).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/20-command-interpretation.png` })

  await page.getByRole('button', { name: 'Send to workforce' }).click()
  await expect(box).toHaveValue('')

  // The run completes with every agent's step recorded, and a recommendation.
  const detail = page.locator('main')
  await expect(detail.getByText('Completed').first()).toBeVisible({ timeout: 20_000 })
  await expect(detail.getByText('Recommendation')).toBeVisible()
  for (const step of ['Resolve scope', 'Forecast demand', 'Project stock and find risks', 'Plan transfers', 'Cost and compare options', 'Recommend a plan'])
    await expect(detail.getByText(step, { exact: true }).last()).toBeVisible()
  await expect(detail.getByRole('img', { name: 'Task graph' })).toBeVisible()

  // Agent outputs are inspectable.
  await detail.getByRole('button', { name: 'Show output' }).first().click()
  await expect(detail.getByText('Positions', { exact: true })).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/21-command-plan.png`, fullPage: true })

  // The plan can be drawn over the twin and cleared again.
  await detail.getByRole('button', { name: 'Show on twin' }).click()
  await expect(page).toHaveURL(/\/twin$/)
  const banner = page.getByRole('status').filter({ hasText: 'recommendation' })
  await expect(banner).toBeVisible()
  await page.waitForTimeout(1200)
  await page.screenshot({ path: `${SHOTS}/22-plan-on-twin.png` })
  await banner.getByRole('button', { name: 'Clear plan overlay' }).click()
  await expect(banner).toBeHidden()
})

test('directives that cannot be acted on are explained, not submitted', async ({ page }) => {
  await login(page, 'director@southern.example')
  await page.getByRole('link', { name: 'Command' }).click()
  await page.getByLabel('Directive').fill('televisions in Chennai')
  await expect(page.getByText(/couldn.t tell what you want done/)).toBeVisible()
  await expect(page.getByRole('button', { name: 'Send to workforce' })).toBeDisabled()
})

test('planner can review directives but cannot submit them', async ({ page }) => {
  await login(page, 'planner@southern.example')
  await page.getByRole('link', { name: 'Command' }).click()
  await expect(page.getByText(/can review directives and their plans but not submit them/)).toBeVisible()
  await expect(page.getByLabel('Directive')).toHaveCount(0)
  await expect(page.getByRole('heading', { name: 'History' })).toBeVisible()
})

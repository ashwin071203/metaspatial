import { expect, test } from '@playwright/test'
import { login, SHOTS } from './helpers'

// These tests change shared simulation state, so they run one after another and always reset.
test.describe.configure({ mode: 'serial' })

test('planner steps the clock, sees live activity, runs and resets the simulation', async ({ page }) => {
  await login(page, 'planner@southern.example')
  const clock = page.locator('header').getByText(/IST$/).first()
  await expect(clock).toBeVisible()
  const start = await clock.textContent()

  // Step one simulated day from the clock menu.
  await page.getByRole('button', { name: 'Simulation options' }).click()
  await page.getByRole('menuitem', { name: 'Advance 1 day' }).click()
  await expect(clock).not.toHaveText(start!)

  // The twin ticker shows events pushed over the live connection.
  await expect(page.getByLabel('Live simulation events').getByRole('button').first()).toBeVisible()
  await page.waitForTimeout(1500)
  await page.screenshot({ path: `${SHOTS}/10-sim-twin-after-step.png` })

  // Overview lists the activity, including stock alerts.
  await page.getByRole('link', { name: 'Overview' }).click()
  const feed = page.getByRole('list', { name: 'Simulation activity' })
  await expect(feed).toBeVisible()
  await expect(feed.getByText(/delivered to/).first()).toBeVisible()
  await page.getByRole('radio', { name: 'Needs attention' }).click()
  await expect(feed.getByText(/Stockout|Below safety stock/).first()).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/11-sim-overview-activity.png` })

  // Run in real time, then pause.
  await page.getByRole('button', { name: 'Run simulation' }).click()
  await expect(page.locator('header').getByText(/\d+ (min|h)\/s/)).toBeVisible()
  const running = await clock.textContent()
  await expect(clock).not.toHaveText(running!, { timeout: 10_000 })
  await page.getByRole('button', { name: 'Pause simulation' }).click()
  await expect(page.locator('header').getByText('Paused')).toBeVisible()

  // Reset restores the baseline time and clears history.
  await page.getByRole('button', { name: 'Simulation options' }).click()
  await page.getByRole('menuitem', { name: 'Reset to baseline…' }).click()
  await expect(page.getByRole('dialog', { name: 'Reset the simulation?' })).toBeVisible()
  await page.getByRole('button', { name: 'Reset simulation' }).click()
  await expect(clock).toHaveText(start!)
  await expect(page.getByRole('dialog')).toHaveCount(0)
})

test('viewer sees the live clock but no simulation controls', async ({ page }) => {
  await login(page, 'viewer@southern.example')
  await expect(page.locator('header').getByText(/IST$/).first()).toBeVisible()
  await expect(page.getByRole('button', { name: 'Run simulation' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Simulation options' })).toHaveCount(0)
})

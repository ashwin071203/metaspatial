import { expect, test } from '@playwright/test'
import { login, SHOTS } from './helpers'

test('login page renders', async ({ page }) => {
  await page.goto('/login')
  await expect(page.getByRole('heading', { name: 'Sign in to your workspace' })).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/01-login.png` })
})

test('wrong password shows a clear error', async ({ page }) => {
  await page.goto('/login')
  await page.getByLabel('Work email').fill('director@southern.example')
  await page.getByLabel('Password').fill('not-the-password-1A!')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('alert')).toContainText('Invalid email or password')
})

test('director explores the 3D twin, a site and its interior', async ({ page }) => {
  await login(page, 'director@southern.example')
  await expect(page).toHaveURL(/\/twin$/)
  await expect(page.locator('canvas')).toBeVisible()
  await expect(page.getByText('Inventory value')).toBeVisible()
  const panel = page.getByRole('complementary', { name: 'Selection details' })
  await expect(panel.getByText('South India distribution')).toBeVisible()
  await page.waitForTimeout(2500)
  await page.screenshot({ path: `${SHOTS}/02-twin-network.png` })

  await panel.getByRole('button', { name: /^Coimbatore CBE-DC/ }).click()
  await expect(panel.getByRole('heading', { name: 'Coimbatore Regional DC' })).toBeVisible()
  await expect(panel.getByText('Stock at risk')).toBeVisible()
  await page.waitForTimeout(1500)
  await page.screenshot({ path: `${SHOTS}/03-twin-site.png` })

  await panel.getByRole('button', { name: 'Walk inside' }).click()
  await expect(page.getByRole('button', { name: 'Network', exact: true })).toBeVisible()
  await page.waitForTimeout(2500)
  await page.screenshot({ path: `${SHOTS}/04-twin-interior.png` })

  await page.getByRole('button', { name: 'Network', exact: true }).click()
  await page.getByRole('radio', { name: '2D map' }).click()
  await expect(page.getByRole('img', { name: 'Network map' })).toBeVisible()
  await page.getByRole('button', { name: /Shipment SHP-26-1003/ }).click()
  await expect(panel.getByText('running behind its committed ETA')).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/05-map2d-shipment.png` })
})

test('overview and inventory filters work', async ({ page }) => {
  await login(page, 'planner@southern.example')
  await page.getByRole('link', { name: 'Executive Overview' }).click()
  await expect(page.getByRole('heading', { name: 'Executive overview' })).toBeVisible()
  await page.waitForTimeout(600)
  await page.screenshot({ path: `${SHOTS}/06-overview.png` })

  await page.getByRole('link', { name: 'Inventory', exact: true }).click()
  await page.getByRole('button', { name: 'At risk' }).click()
  await expect(page).toHaveURL(/status=atrisk/)
  await expect(page.getByRole('row').nth(1)).toContainText('CBE-DC')
  await page.screenshot({ path: `${SHOTS}/07-inventory.png` })

  await page.getByLabel('Search SKUs and products').fill('Voltis Nova')
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/search=Voltis/)
  await expect(page.getByText(/of 8 positions/)).toBeVisible()
})

test('viewer sees only permitted navigation and is blocked from admin', async ({ page }) => {
  await login(page, 'viewer@southern.example')
  await expect(page.getByRole('link', { name: 'Inventory', exact: true })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Members & Roles' })).toHaveCount(0)
  await page.goto(page.url().replace(/\/twin$/, '/admin'))
  await expect(page.getByText("You don't have access to this area")).toBeVisible()
})

test('admin reassigns a role, sees it audited, then restores it', async ({ page }) => {
  await login(page, 'admin@southern.example')
  await page.getByRole('link', { name: 'Members & Roles' }).click()
  const select = page.getByLabel('Role for Arjun Menon')
  await select.selectOption({ label: 'Viewer' })
  await expect(page.getByText('Arjun Menon is now Viewer.')).toBeVisible()
  await select.selectOption({ label: 'Supply Chain Planner' })
  await expect(page.getByText('Arjun Menon is now Supply Chain Planner.')).toBeVisible()
  await page.getByRole('tab', { name: 'Roles & permissions' }).click()
  await expect(page.getByRole('checkbox', { name: 'Viewer: View the supply chain twin, warehouses and routes' })).toBeChecked()
  await page.screenshot({ path: `${SHOTS}/08-roles.png` })

  await page.getByRole('link', { name: 'Audit Trail' }).click()
  await expect(page.getByRole('cell', { name: 'member.role.assign' }).first()).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/09-audit.png` })
})

test('a user from another organization cannot open this workspace', async ({ page }) => {
  await login(page, 'director@southern.example')
  const southernUrl = page.url()
  await page.getByRole('button', { name: 'Account menu' }).click()
  await page.getByRole('menuitem', { name: 'Sign out' }).click()
  await login(page, 'admin@northwind.example')
  await page.goto(southernUrl)
  await expect(page.getByText('Workspace not found')).toBeVisible()
})

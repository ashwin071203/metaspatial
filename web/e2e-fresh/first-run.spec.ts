import { expect, test, type Browser, type Page } from '@playwright/test'

const SHOTS = process.env.E2E_SHOTS ?? 'test-results/shots'
const CODE = process.env.E2E_SETUP_CODE ?? ''
const ADMIN = { name: 'Olivia Owner', email: 'owner@acme.test', password: 'Owner-Pass-2026!' }
const INVITEE = { name: 'Dev Director', email: 'director@acme.test', password: 'Director-Pass-2026!' }

async function newPage(browser: Browser) {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, viewport: { width: 1600, height: 960 } })
  return ctx.newPage()
}

async function fillNewPassword(page: Page, password: string) {
  await page.locator('#new-password').fill(password)
}

test('an empty installation is set up, invites a colleague, resets a password and changes one', async ({ page, browser }) => {
  test.skip(!CODE, 'Set E2E_SETUP_CODE to the API\'s Setup__Code.')

  // 1. Sign-in sends an empty installation to setup; there are no demo accounts.
  await page.goto('/login')
  await expect(page).toHaveURL(/\/setup$/)
  await expect(page.getByText('Demo accounts')).toHaveCount(0)
  await page.getByLabel('Setup code').fill('WRONG-CODE-0000')
  await page.getByLabel('Organization name').fill('Acme Distribution')
  await page.getByLabel('Your name').fill(ADMIN.name)
  await page.getByLabel('Your work email').fill(ADMIN.email)
  await fillNewPassword(page, 'weak')
  await expect(page.getByText('At least 10 characters.')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Create organization' })).toBeDisabled()
  await fillNewPassword(page, ADMIN.password)
  await page.screenshot({ path: `${SHOTS}/70-setup.png` })
  await page.getByRole('button', { name: 'Create organization' }).click()
  await expect(page.getByRole('alert')).toContainText('setup code is not correct')
  await page.getByLabel('Setup code').fill(CODE)
  await page.getByRole('button', { name: 'Create organization' }).click()

  // 2. A live, empty workspace: honest empty states, no simulation clock, simulation-only modules hidden.
  await expect(page).toHaveURL(/\/w\/[0-9a-f-]+\/twin$/, { timeout: 30_000 })
  await expect(page.getByText('No sites yet')).toBeVisible()
  await expect(page.getByText('Live', { exact: true })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Command' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: /simulation/i })).toHaveCount(0)
  await page.screenshot({ path: `${SHOTS}/71-live-empty-twin.png` })

  // 3. Invite a colleague; the link is shown once.
  await page.getByRole('link', { name: 'Members & Roles' }).click()
  await page.getByRole('button', { name: 'Invite someone' }).click()
  await page.getByLabel('Work email').fill(INVITEE.email)
  await page.getByLabel('Name').fill(INVITEE.name)
  await page.getByLabel('Role').selectOption({ label: 'Operations Director' })
  await page.getByRole('button', { name: 'Create invitation' }).click()
  const link = await page.getByRole('textbox', { name: 'Link' }).inputValue()
  expect(link).toMatch(/\/invite\/[A-Za-z0-9_-]+$/)
  await page.screenshot({ path: `${SHOTS}/72-invitation-link.png` })
  await page.getByRole('button', { name: 'Done' }).click()
  await expect(page.getByRole('region', { name: 'Invitations' }).getByText(INVITEE.email)).toBeVisible()

  // 4. The colleague accepts it in their own browser.
  const guest = await newPage(browser)
  await guest.goto(link)
  await expect(guest.getByRole('heading', { name: 'Join Main network' })).toBeVisible()
  await fillNewPassword(guest, INVITEE.password)
  await guest.screenshot({ path: `${SHOTS}/73-accept-invitation.png` })
  await guest.getByRole('button', { name: 'Create account and join' }).click()
  await expect(guest).toHaveURL(/\/w\/[0-9a-f-]+\//)
  await guest.goto(link)
  await expect(guest.getByText("This invitation can't be used")).toBeVisible()

  // 5. The admin issues a password reset link; the colleague sets a new password and signs in with it.
  await page.reload()
  const row = page.getByRole('row').filter({ hasText: INVITEE.email })
  await expect(row.locator('select option:checked')).toHaveText('Operations Director')
  await row.getByRole('button', { name: 'Reset link' }).click()
  const reset = await page.getByRole('textbox', { name: 'Link' }).inputValue()
  await page.getByRole('button', { name: 'Done' }).click()
  const anon = await newPage(browser)
  await anon.goto(reset)
  await fillNewPassword(anon, 'Director-New-2026!')
  await anon.getByRole('button', { name: 'Set password' }).click()
  await expect(anon).toHaveURL(/\/login$/)
  await anon.getByLabel('Work email').fill(INVITEE.email)
  await anon.getByLabel('Password').fill('Director-New-2026!')
  await anon.getByRole('button', { name: 'Sign in' }).click()
  await expect(anon).toHaveURL(/\/w\/[0-9a-f-]+\//)

  // 6. They change it themselves from the account menu.
  await anon.getByRole('button', { name: 'Account menu' }).click()
  await anon.getByRole('menuitem', { name: 'Change password' }).click()
  await anon.getByLabel('Current password').fill('Director-New-2026!')
  await fillNewPassword(anon, 'Director-Third-2026!')
  await anon.getByRole('dialog').getByRole('button', { name: 'Change password' }).click()
  await expect(anon.getByText('Password changed')).toBeVisible()

  // 7. Removing the member ends their access.
  await row.getByRole('button', { name: 'Remove' }).click()
  await page.getByRole('button', { name: 'Remove member' }).click()
  await expect(page.getByRole('row').filter({ hasText: INVITEE.email })).toHaveCount(0)
})

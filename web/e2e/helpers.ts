import { expect, type Page } from '@playwright/test'

export const SHOTS = process.env.E2E_SHOTS ?? 'test-results/shots'

export async function login(page: Page, email: string) {
  await page.goto('/login')
  await page.getByLabel('Work email').fill(email)
  await page.getByLabel('Password').fill(process.env.DEMO_PASSWORD!)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).toHaveURL(/\/w\/[0-9a-f-]+\//)
}

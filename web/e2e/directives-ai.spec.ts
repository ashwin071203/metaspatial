import { expect, test, type Page } from '@playwright/test'
import { login, SHOTS } from './helpers'

const composer = (page: Page) => page.getByLabel('Directive').locator('xpath=..')

// The dev server runs without an Anthropic key, so the real API reports AI as off. The "on" path stubs the two AI
// endpoints at the network layer to exercise the UI; the server-side behaviour is covered by the API tests.

test('without an API key the composer says AI reading is off and uses the built-in parser', async ({ page }) => {
  await login(page, 'director@southern.example')
  await page.getByRole('link', { name: 'Command' }).click()
  await expect(page.getByText(/AI reading is off/)).toBeVisible()
  await expect(page.getByRole('button', { name: 'Read with AI' })).toHaveCount(0)
  await page.getByLabel('Directive').fill('Assess stock-out risk at every site for the next 5 days')
  await expect(composer(page).getByText('Built-in reading')).toBeVisible()
})

test('an AI reading replaces the preview, is labelled, and is what gets submitted', async ({ page }) => {
  const text = 'Kovai is going to run dry on phones before Pongal, sort it out within 2 lakh'
  await page.route('**/directives/assistant', r => r.fulfill({ json: { enabled: true, model: 'claude-opus-5-5' } }))
  await page.route('**/directives/interpret', r => r.fulfill({
    json: {
      requirements: { intent: 'replenish', warehouseCodes: ['CBE-DC'], categories: ['Smartphones'], skus: [], horizonDays: 7, budgetInr: 200000, demandSurgePercent: null, urgent: false },
      intentLabel: 'Prevent stock-outs', restatement: 'Prevent smartphone stock-outs at Coimbatore over 7 days within ₹2 L.',
      tokens: [{ kind: 'site', text: 'Kovai', label: 'Coimbatore (CBE-DC)' }, { kind: 'budget', text: 'within 2 lakh', label: 'Budget ₹2 L' }],
      notes: ['Assumed "before Pongal" means the next 7 days.'], isActionable: true, problem: null, source: 'ai', model: 'claude-opus-5-5',
    },
  }))
  let submitted: { text: string; useAi: boolean } | null = null
  await page.route('**/directives', async r => {
    if (r.request().method() !== 'POST') return r.continue()
    submitted = r.request().postDataJSON()
    // Answer here so this test leaves no directive behind for other specs.
    await r.fulfill({ status: 409, json: { title: 'Stubbed in test', status: 409 } })
  })

  await login(page, 'director@southern.example')
  await page.getByRole('link', { name: 'Command' }).click()
  await page.getByLabel('Directive').fill(text)
  await expect(composer(page).getByText('Built-in reading')).toBeVisible()

  await page.getByRole('button', { name: 'Read with AI' }).click()
  await expect(composer(page).getByText('AI reading', { exact: true })).toBeVisible()
  await expect(composer(page).getByText('claude-opus-5-5')).toBeVisible()
  await expect(page.getByText('Assumed "before Pongal" means the next 7 days.')).toBeVisible()
  await page.screenshot({ path: `${SHOTS}/60-command-ai-reading.png` })

  await page.getByRole('button', { name: 'Send to workforce' }).click()
  await expect.poll(() => submitted).toEqual({ text, useAi: true })

  // Editing the text drops the AI reading and returns to the live built-in preview.
  await page.getByLabel('Directive').fill(`${text}!`)
  await expect(composer(page).getByText('Built-in reading')).toBeVisible()
})

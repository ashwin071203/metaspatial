import { defineConfig } from '@playwright/test'

/**
 * First-run journey against an EMPTY, throwaway installation (never your real database): web on :5175 (npm run dev:fresh)
 * and an API on :5082 started with an empty database, Setup__Code=$E2E_SETUP_CODE and Setup__RequireCode=true. See README → Tests.
 */
export default defineConfig({
  testDir: './e2e-fresh',
  timeout: 180_000,
  expect: { timeout: 10_000 },
  workers: 1,
  reporter: [['list']],
  use: {
    baseURL: process.env.E2E_FRESH_URL ?? 'http://localhost:5175',
    channel: 'chrome',
    viewport: { width: 1600, height: 960 },
    screenshot: 'only-on-failure',
    launchOptions: { args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader'] },
  },
})

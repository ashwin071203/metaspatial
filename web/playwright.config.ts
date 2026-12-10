import { defineConfig } from '@playwright/test'
import { readFileSync } from 'node:fs'

// Demo password comes from the local .env (never hard-coded).
const env = Object.fromEntries(readFileSync(new URL('../.env', import.meta.url), 'utf8').split(/\r?\n/).filter(l => l.includes('=')).map(l => l.split(/=(.*)/s).slice(0, 2)))
process.env.DEMO_PASSWORD ??= env.DEMO_PASSWORD

export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  expect: { timeout: 10_000 },
  fullyParallel: false,
  // Specs share one live, seeded database and the simulation spec changes it; run them one at a time.
  workers: 1,
  reporter: [['list']],
  globalSetup: './e2e/global-setup.ts',
  globalTeardown: './e2e/global-setup.ts',
  use: {
    // The suite needs the demo companies: run it against the demo stack (npm run dev:demo, API on :5081 with Seed__Demo=true).
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:5174',
    channel: 'chrome',
    viewport: { width: 1600, height: 960 },
    screenshot: 'only-on-failure',
    launchOptions: { args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader'] },
  },
})

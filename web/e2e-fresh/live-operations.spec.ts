import { expect, test, type Browser, type Page } from '@playwright/test'

/**
 * Runs after first-run.spec.ts on the same empty installation: the administrator sets up master data from CSV, then a
 * procurement manager and a logistics manager record real operations: opening stock, a sale, a purchase order received
 * into stock, and a shipment departed and delivered.
 */
const SHOTS = process.env.E2E_SHOTS ?? 'test-results/shots'
const CODE = process.env.E2E_SETUP_CODE ?? ''
const ADMIN = { email: 'owner@acme.test', password: 'Owner-Pass-2026!' }

async function signIn(page: Page, email: string, password: string) {
  await page.goto('/login')
  await page.getByLabel('Work email').fill(email)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).toHaveURL(/\/w\/[0-9a-f-]+\//)
}

async function importCsv(page: Page, tab: string, csv: string) {
  await page.getByRole('tab', { name: tab }).click()
  await page.getByRole('button', { name: 'Import CSV' }).click()
  await page.getByLabel('CSV content').fill(csv)
  await page.getByRole('button', { name: 'Check file' }).click()
  await page.getByRole('button', { name: /^Import \d+ rows$/ }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
}

async function member(browser: Browser, admin: Page, email: string, role: string, password: string) {
  await admin.getByRole('link', { name: 'Members & Roles' }).click()
  await admin.getByRole('button', { name: 'Invite someone' }).click()
  await admin.getByLabel('Work email').fill(email)
  await admin.getByLabel('Name').fill(role)
  await admin.getByLabel('Role').selectOption({ label: role })
  await admin.getByRole('button', { name: 'Create invitation' }).click()
  const link = await admin.getByRole('textbox', { name: 'Link' }).inputValue()
  await admin.getByRole('button', { name: 'Done' }).click()
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, viewport: { width: 1600, height: 960 } })
  const page = await ctx.newPage()
  await page.goto(link)
  await page.locator('#new-password').fill(password)
  await page.getByRole('button', { name: 'Create account and join' }).click()
  await expect(page).toHaveURL(/\/w\/[0-9a-f-]+\//)
  return page
}

async function go(page: Page, link: string) {
  // Follow the sidebar link by URL: the 3D twin a member lands on renders in software in headless Chrome and can starve clicks.
  const href = await page.getByRole('link', { name: link, exact: true }).getAttribute('href')
  await page.goto(href!)
  await expect(page.getByRole('heading', { level: 1, name: link })).toBeVisible()
}

test('master data from CSV, then stock, a purchase order and a shipment recorded by the people who do them', async ({ page, browser }) => {
  test.skip(!CODE, 'Set E2E_SETUP_CODE to the API\'s Setup__Code.')
  test.setTimeout(420_000) // one journey through four roles and several pages

  // 1. The administrator imports master data.
  await signIn(page, ADMIN.email, ADMIN.password)
  await go(page, 'Master data')
  await importCsv(page, 'Categories', 'name\nTelevisions\nAudio\n')
  await importCsv(page, 'Sites', 'code,name,city,kind,latitude,longitude,capacity_m3\nCHN-HUB,Chennai Hub,Chennai,Hub,13.08,80.27,5000\nMDU-DC,Madurai DC,Madurai,Regional,9.93,78.12,1500\n')
  await importCsv(page, 'Lanes', 'origin_code,destination_code,distance_km,transit_hours,toll_per_trip\nCHN-HUB,MDU-DC,460,9,900\n')
  await importCsv(page, 'Fleet', 'registration,type,capacity_m3,payload_kg,cost_per_km,home_site_code\nTN 01 AB 1234,Truck20Ft,30,7000,40,CHN-HUB\n')
  await importCsv(page, 'Products', 'sku,name,category,unit_cost,unit_price,unit_volume_m3\nTV-55,55-inch LED TV,Televisions,32000,41990,0.2\nSB-200,Soundbar 200W,Audio,6000,8990,0.05\n')
  await importCsv(page, 'Suppliers', 'code,name,city,categories,lead_time_days\nKNK,Konkan Imports,Mumbai,Televisions;Audio,5\n')
  await expect(page.getByRole('cell', { name: 'Konkan Imports' })).toBeVisible()

  // 2. Procurement and logistics managers join.
  const buyer = await member(browser, page, 'buyer@acme.test', 'Procurement Manager', 'Buyer-Pass-2026!')
  const dispatcher = await member(browser, page, 'dispatch@acme.test', 'Logistics Manager', 'Dispatch-Pass-2026!')

  // 3. The buyer imports opening stock and records a sale.
  await go(buyer, 'Inventory')
  await expect(buyer.getByText('No stock recorded yet')).toBeVisible()
  await buyer.getByRole('button', { name: 'Import opening stock' }).click()
  await buyer.getByRole('button', { name: /Opening stock/ }).click()
  await buyer.getByLabel('CSV content').fill('site_code,sku,quantity\nCHN-HUB,TV-55,100\nCHN-HUB,SB-200,40\n')
  await buyer.getByRole('button', { name: 'Check file' }).click()
  await buyer.getByRole('button', { name: 'Import 2 rows' }).click()
  const tvRow = buyer.getByRole('row').filter({ hasText: 'TV-55' })
  await expect(tvRow.getByRole('cell').nth(3)).toHaveText('100')

  await buyer.getByRole('button', { name: 'Record movement' }).click()
  await buyer.getByLabel('Movement', { exact: true }).selectOption('Sale')
  await buyer.getByLabel('Site', { exact: true }).selectOption({ label: 'CHN-HUB · Chennai' })
  await buyer.getByLabel('Product', { exact: true }).selectOption({ label: 'TV-55 · 55-inch LED TV' })
  await buyer.getByLabel('Quantity', { exact: true }).fill('6')
  await buyer.getByLabel('Reference (optional)', { exact: true }).fill('INV-1001')
  await buyer.screenshot({ path: `${SHOTS}/83-record-sale.png` })
  await buyer.getByRole('button', { name: 'Record', exact: true }).click()
  await expect(tvRow.getByRole('cell').nth(3)).toHaveText('94')

  // 4. The buyer places a purchase order and receives it into stock.
  await go(buyer, 'Procurement')
  await expect(buyer.getByRole('radio', { name: 'RFQs' })).toHaveCount(0)
  await buyer.getByRole('button', { name: 'New purchase order' }).click()
  await buyer.getByLabel('Supplier (optional)', { exact: true }).selectOption({ label: 'KNK · Konkan Imports' })
  await buyer.getByLabel('Deliver to', { exact: true }).selectOption({ label: 'CHN-HUB · Chennai' })
  await buyer.getByLabel('Product', { exact: true }).selectOption({ label: 'TV-55 · 55-inch LED TV' })
  await buyer.getByLabel('Units', { exact: true }).fill('20')
  await buyer.getByLabel('Unit price (₹)', { exact: true }).fill('31500')
  await buyer.getByRole('button', { name: 'Place order' }).click()
  const po = buyer.getByRole('row').filter({ hasText: 'TV-55' })
  await expect(po.getByText('Open', { exact: true })).toBeVisible()
  await buyer.screenshot({ path: `${SHOTS}/84-live-purchase-order.png` })
  await po.getByRole('button', { name: 'Receive' }).click()
  await buyer.getByRole('button', { name: 'Receive into stock' }).click()
  await expect(buyer.getByText('No open purchase orders')).toBeVisible()

  // 5. The dispatcher plans a truck, marks it departed, then delivered.
  await go(dispatcher, 'Logistics')
  await dispatcher.getByLabel('From', { exact: true }).selectOption({ label: 'CHN-HUB' })
  await expect(dispatcher.getByLabel('Truck', { exact: true })).toHaveValue(/.+/)
  // 100 opening + 20 received − 6 sold.
  await dispatcher.getByLabel('Product line 1').selectOption({ label: 'TV-55 · 114 free' })
  await dispatcher.getByLabel('Units for line 1').fill('30')
  await dispatcher.getByRole('button', { name: 'Plan shipment' }).click()
  const ship = dispatcher.getByRole('row').filter({ hasText: 'CHN-HUB' }).filter({ hasText: 'MDU-DC' }).first()
  await ship.getByRole('button', { name: /^Mark .* departed$/ }).click()
  await expect(ship.getByRole('button', { name: /^Mark .* delivered$/ })).toBeVisible()
  await dispatcher.screenshot({ path: `${SHOTS}/85-live-shipment.png` })

  // 5b. The driver opens the private link on a phone and shares GPS; the dispatcher sees the real position on the twin.
  await ship.getByRole('button', { name: /^GPS link for/ }).click()
  const track = await dispatcher.getByRole('textbox', { name: 'Link' }).inputValue()
  expect(track).toContain('/track#')
  await dispatcher.getByRole('button', { name: 'Done' }).click()
  await expect(ship.getByText('GPS: driver not sharing yet')).toBeVisible()
  const cab = await browser.newContext({ baseURL: test.info().project.use.baseURL, viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true,
    permissions: ['geolocation'], geolocation: { latitude: 11.94, longitude: 79.49, accuracy: 9 } })
  const phone = await cab.newPage()
  await phone.goto(track)
  await expect(phone.getByText('TN 01 AB 1234')).toBeVisible()
  await phone.screenshot({ path: `${SHOTS}/87-driver-start.png` })
  await phone.getByRole('button', { name: 'Start sharing my location' }).click()
  await expect(phone.getByText(/Last sent just now · accurate to 9 m/)).toBeVisible()
  await phone.screenshot({ path: `${SHOTS}/88-driver-sharing.png` })
  await expect(ship.getByText('GPS live · seen just now')).toBeVisible()

  const logistics = dispatcher.url()
  await dispatcher.goto(logistics.replace(/logistics$/, 'twin'))
  await dispatcher.getByRole('button', { name: /SHP-/ }).first().click()
  await expect(dispatcher.getByText('GPS live')).toBeVisible()
  await dispatcher.screenshot({ path: `${SHOTS}/89-twin-gps.png` })
  // The truck drives on: the open twin follows without a reload.
  const toGo = dispatcher.getByText('To go, straight line').locator('..')
  await expect(toGo).toContainText('269 km')
  // Parked for two reporting intervals: still live, because the phone keeps confirming the same place.
  await dispatcher.waitForTimeout(32_000)
  await expect(phone.getByText(/Last sent just now/)).toBeVisible()
  await cab.setGeolocation({ latitude: 10.79, longitude: 78.7, accuracy: 9 })
  await expect(toGo).toContainText(/11\d km/, { timeout: 60_000 })
  await expect(dispatcher.getByText('GPS live')).toBeVisible()
  await dispatcher.getByRole('radio', { name: '2D map' }).click()
  await expect(dispatcher.getByRole('button', { name: /^Shipment SHP-.*GPS position$/ })).toBeVisible()
  await dispatcher.screenshot({ path: `${SHOTS}/90-twin-gps-2d.png` })
  await phone.getByRole('button', { name: 'Stop sharing' }).click()
  await expect(dispatcher.getByText('GPS stopped')).toBeVisible()
  await phone.getByRole('button', { name: 'Start sharing my location' }).click()
  await expect(phone.getByText('Sharing your location')).toBeVisible()
  await dispatcher.goto(logistics)
  await ship.getByRole('button', { name: /^Mark .* delivered$/ }).click()
  await expect(dispatcher.getByText('Nothing planned or moving right now.')).toBeVisible()
  // Delivery ends the sharing on the phone by itself.
  await expect(phone.getByText(/This trip is finished/)).toBeVisible({ timeout: 30_000 })

  // 6. The ledger shows every entry; positions reflect them.
  await go(buyer, 'Inventory')
  await buyer.getByRole('radio', { name: 'Ledger' }).click()
  const ledger = buyer.getByRole('table', { name: 'Stock ledger' })
  for (const kind of ['Opening stock', 'Sale', 'Receipt', 'Transfer out', 'Transfer in'])
    await expect(ledger.getByText(kind, { exact: true }).first()).toBeVisible()
  await buyer.screenshot({ path: `${SHOTS}/86-stock-ledger.png` })
  await buyer.getByRole('radio', { name: 'Positions' }).click()
  await expect(buyer.getByRole('row').filter({ hasText: 'CHN-HUB' }).filter({ hasText: 'TV-55' }).getByRole('cell').nth(3)).toHaveText('84')
  await expect(buyer.getByRole('row').filter({ hasText: 'MDU-DC' }).filter({ hasText: 'TV-55' }).getByRole('cell').nth(3)).toHaveText('30')
})

// The page itself: its files, the connection window, the status line and the undo bar.
const fs = require('fs'), path = require('path');
const { test, expect, NOW, CONNECTED, DISCONNECTED, fail } = require('./fake-api');

test('loads every file in static/css and static/js, and asks the browser to check them for updates', async ({ page }) => {
  const seen = {};
  page.on('response', r => { seen[new URL(r.url()).pathname] = r; });
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'What do you want to do in XProtect?' })).toBeVisible();
  const files = ['css', 'js'].flatMap(d => fs.readdirSync(path.join(__dirname, '../../static', d)).map(f => `/static/${d}/${f}`));
  expect(files.length).toBeGreaterThan(10);
  for (const f of ['/', ...files]) {
    expect(seen[f], `${f} is not used by index.html`).toBeTruthy();
    expect(seen[f].status(), f).toBe(200);
    expect(seen[f].headers()['cache-control'], f).toBe('no-cache');
  }
  expect(await page.evaluate(() => getComputedStyle(document.body).backgroundColor)).toBe('rgb(8, 25, 39)');
});

test('says what is missing in the setup', async ({ page, api }) => {
  Object.assign(api.answers['GET /api/status'], { api_key_set: false, powershell: null });
  await page.goto('/');
  await expect(page.locator('#status')).toContainText('Connected to Lab');
  await expect(page.locator('#status')).toContainText('AI provider not configured');
  await expect(page.locator('#status')).toContainText('PowerShell not found');
});

test('asks to connect first, and signs in with a user name and password', async ({ page, api }) => {
  api.answers['GET /api/connection'] = DISCONNECTED;
  api.answers['POST /api/connect'] = fail(502, 'The password is wrong.');
  await page.goto('/');
  const dlg = page.getByRole('dialog', { name: 'Connect to XProtect' });
  await expect(dlg).toBeVisible();
  await expect(dlg.getByLabel('Password')).toBeHidden();
  await dlg.getByLabel('Management server').fill('http://lab');
  await dlg.getByLabel('Milestone basic user').check();
  await dlg.getByLabel('User name').fill('rob');
  await dlg.getByLabel('Password').fill('secret');
  await dlg.getByRole('button', { name: 'Connect' }).click();
  await expect(dlg.getByText('The password is wrong.')).toBeVisible();
  await expect(dlg.getByLabel('Password')).toHaveValue('');   // never left on the page

  api.answers['POST /api/connect'] = CONNECTED;
  api.answers['GET /api/connection'] = CONNECTED;
  await dlg.getByLabel('Password').fill('right');
  await dlg.getByRole('button', { name: 'Connect' }).click();
  await expect(dlg).toBeHidden();
  await expect(page.locator('#status')).toContainText('Connected to Lab');
  expect(api.sent('POST /api/connect')[1]).toEqual({ mode: 'basic', server: 'http://lab', username: 'rob', password: 'right', secure_only: false, include_child_sites: false });
});

test('connects again with a recent connection', async ({ page, api }) => {
  api.answers['GET /api/connection'] = { ...DISCONNECTED, recent: [{ profile: 'lab', name: 'Lab', server: 'http://lab', auth: 'windows', include_child_sites: true }] };
  api.answers['POST /api/connect'] = CONNECTED;
  await page.goto('/');
  await page.locator('#recentList button').click();
  await expect(page.locator('#connDlg')).toBeHidden();
  expect(api.sent('POST /api/connect')).toEqual([{ mode: 'profile', profile: 'lab', include_child_sites: true }]);
});

test('the status strip shows figures and opens the report behind them', async ({ page, api }) => {
  api.answers['POST /api/chat'] = { explanation: 'Disk usage.', powershell_code: '', requires_approval: false };
  await page.goto('/');
  const strip = page.locator('#glance');
  await expect(strip).toContainText('Cameras OK 19/20');
  await expect(strip.locator('.bad')).toHaveText('Fullest disk 92%');
  await strip.getByText('Fullest disk').click();
  await expect(page.locator('.msg-user.report')).toContainText(/disk/i);
  expect(api.sent('POST /api/chat')[0].report).toBe('storage');
});

test('a camera that will be switched back shows in the undo bar', async ({ page, api }) => {
  api.answers['GET /api/undo'] = { now: NOW, pending: [{ id: 'u1', name: 'Front gate', state: 'Enable', due: NOW + 600 }], recent: [] };
  api.answers['POST /api/undo/u1/cancel'] = () => { api.answers['GET /api/undo'] = { now: NOW, pending: [], recent: [] }; return {}; };
  await page.goto('/');
  const bar = page.locator('#undoBar');
  await expect(bar).toContainText("'Front gate' goes back to enabled");
  await expect(bar).toContainText('(in 10 min)');
  await bar.getByRole('button', { name: 'Cancel' }).click();
  await expect(bar).toBeHidden();
});

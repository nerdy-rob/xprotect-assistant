// The page itself: its files, the connection window, the status line and the undo bar.
const fs = require('fs'), path = require('path');
const { test, expect, NOW, CONNECTED, DISCONNECTED, model, update, fail } = require('./fake-api');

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
  Object.assign(api.answers['GET /api/status'], { provider: 'openai', api_key_set: false, powershell: null });
  await page.goto('/');
  await expect(page.locator('#status')).toContainText('Connected to Lab');
  await expect(page.locator('#status')).toContainText('There is no API key for OpenAI yet.');
  await expect(page.locator('#status')).toContainText('PowerShell was not found.');
  await page.locator('#status .warn').first().getByRole('button', { name: 'Settings' }).click();
  await expect(page.getByRole('dialog', { name: 'Settings' })).toBeVisible();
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

test('a missing AI model can be downloaded, with progress, and the strip goes away when it is ready', async ({ page, api }) => {
  api.answers['GET /api/model'] = model({ installed: false, up_to_date: false });
  api.answers['POST /api/model/download'] = () => api.answers['GET /api/model'] = model({ installed: false, up_to_date: false, state: 'downloading', done: 0.7e9, total: 1.4e9 });
  await page.goto('/');
  const bar = page.locator('#modelBar');
  await expect(bar).toContainText('The AI model is not on this PC yet. It is a one-time download of 1.4 GB');
  await bar.getByRole('button', { name: 'Download', exact: true }).click();
  await expect(bar).toContainText('Downloading the AI model: 50% (0.7 of 1.4 GB)');
  await expect(bar.getByRole('button', { name: 'Stop' })).toBeVisible();
  api.answers['GET /api/model'] = model();
  await expect(bar).toBeHidden();
});

test('a failed model download says why and can be tried again', async ({ page, api }) => {
  api.answers['GET /api/model'] = model({ installed: false, up_to_date: false, error: 'The download stopped.' });
  await page.goto('/');
  await expect(page.locator('#modelBar .bad')).toHaveText('The download stopped.');
  await expect(page.locator('#modelBar').getByRole('button', { name: 'Download', exact: true })).toBeEnabled();
});

test('shows the version, and the build number of a test build', async ({ page, api }) => {
  api.answers['GET /api/status'].version = '2.3.0-build.126';
  await page.goto('/');
  await expect(page.locator('#version')).toHaveText('Version 2.3.0 (build 126)');
  api.answers['GET /api/status'].version = '2.3.0';
  await page.reload();
  await expect(page.locator('#version')).toHaveText('Version 2.3.0');
});

test('after an update the dashboard reloads itself, and the chat asks first', async ({ page, api }) => {
  await page.clock.install();
  const update = async v => {
    api.answers['GET /api/status'].version = v;
    await page.clock.runFor(31000);
  };
  await page.goto('/');
  await expect(page.locator('#status')).toContainText('Connected to');
  await update('1.0.0');
  await expect(page.locator('#updateBar')).toContainText('was updated');
  await page.locator('#updateBar').getByRole('button', { name: 'Reload' }).click();
  await expect(page.locator('#updateBar')).toBeHidden();

  await page.goto('/#dashboard');
  await expect(page.locator('.d-tile').first()).toBeVisible();
  const reloaded = page.waitForEvent('load');
  await update('1.0.1');
  await reloaded;
  await expect(page.locator('.d-tile').first()).toBeVisible();
  await expect(page.locator('#updateBar')).toBeHidden();
});

const NEWER = { current: '2.4.0', available: true, latest: '2.4.1', size: 81e6, page: 'https://github.com/nerdy-rob/xprotect-assistant/releases/tag/v2.4.1',
  notes: '- New report **Server health**: stopped\n  services.\n- Uses `UPDATE_CHECK` <img src=x>' };

test('a newer version is offered with its notes, and the page follows the update and reloads', async ({ page, api }) => {
  api.answers['GET /api/update'] = update(NEWER);
  api.answers['POST /api/update/install'] = () => api.answers['GET /api/update'] = update({ ...NEWER, state: 'downloading', done: 40.5e6 });
  await page.goto('/');
  const bar = page.locator('#appBar');
  await expect(bar).toContainText('XProtect Assistant 2.4.1 is available. You have 2.4.0.');
  await bar.getByRole('button', { name: "What's new" }).click();
  await expect(bar.locator('.notes li')).toHaveText(['New report Server health: stopped services.', 'Uses UPDATE_CHECK <img src=x>']);
  await bar.getByRole('button', { name: 'Update (81 MB)' }).click();
  await expect(bar).toContainText('Downloading version 2.4.1: 50%');
  api.answers['GET /api/update'] = update({ ...NEWER, state: 'installing' });
  await expect(bar).toContainText('administrator approval');
  // The app goes away, and the new version answers
  api.answers['GET /api/update'] = fail(503, 'away');
  const reloaded = page.waitForEvent('load');
  api.answers['GET /api/status'].version = '2.4.1';
  await reloaded;
  await expect(page.locator('#version')).toHaveText('Version 2.4.1');
});

test('an update that failed says why and can be tried again', async ({ page, api }) => {
  api.answers['GET /api/update'] = update({ ...NEWER, error: 'The installation was cancelled.' });
  await page.goto('/');
  await expect(page.locator('#appBar .bad')).toHaveText('The installation was cancelled.');
  await expect(page.locator('#appBar').getByRole('button', { name: 'Update (81 MB)' })).toBeEnabled();
});

test('Not now hides a version until the user looks for updates', async ({ page, api }) => {
  api.answers['GET /api/update'] = update(NEWER);
  api.answers['POST /api/update/check'] = update(NEWER);
  await page.goto('/');
  const bar = page.locator('#appBar');
  await bar.getByRole('button', { name: 'Not now' }).click();
  await page.reload();
  const check = page.getByRole('button', { name: 'Check for updates' });
  await expect(check).toBeVisible();
  await expect(bar).toBeHidden();
  await check.click();
  await expect(bar).toContainText('2.4.1 is available');
  api.answers['POST /api/update/check'] = update();
  await check.click();
  await expect(page.locator('#checkUpdate')).toHaveText('Up to date');
  await expect(bar).toBeHidden();
});

test('a copy the installer did not put there only links to the release', async ({ page, api }) => {
  api.answers['GET /api/update'] = update({ ...NEWER, can_install: false });
  await page.goto('/');
  await expect(page.locator('#appBar').getByRole('link', { name: 'Download it from the release page' })).toBeVisible();
  await expect(page.locator('#appBar').getByRole('button', { name: /^Update/ })).toHaveCount(0);
});

test('a newer AI model downloads by itself', async ({ page, api }) => {
  api.answers['GET /api/model'] = model({ up_to_date: false, auto: true });
  await page.goto('/');
  await expect(page.locator('#modelBar')).toContainText('downloads by itself. The current one works until then.');
});

// The settings window.
const { test, expect, DISCONNECTED, settings, model, fail } = require('./fake-api');

async function open(page) {
  await page.goto('/');
  await page.locator('#openSettings').click();
  const dlg = page.getByRole('dialog', { name: 'Settings' });
  await expect(dlg.getByText('Which AI to use')).toBeVisible();
  return dlg;
}

test('sends only what was changed, and says it is in use', async ({ page, api }) => {
  api.answers['POST /api/settings'] = settings({ GLANCE_MINUTES: '10' });
  const dlg = await open(page), save = dlg.getByRole('button', { name: 'Save', exact: true });
  await expect(save).toBeDisabled();
  await dlg.getByRole('tab', { name: 'Dashboard' }).click();
  await expect(dlg.getByText('Which AI to use')).toBeHidden();
  await dlg.getByLabel('Check XProtect every').fill('10');
  await save.click();
  await expect(dlg.getByText('Saved. The changes are in use now.')).toBeVisible();
  await expect(dlg.getByLabel('Check XProtect every')).toHaveValue('10');
  await expect(save).toBeDisabled();
  expect(api.sent('POST /api/settings')).toEqual([{ values: { GLANCE_MINUTES: '10' } }]);
});

test('a refused value says why, and what was typed stays', async ({ page, api }) => {
  api.answers['POST /api/settings'] = fail(400, 'Check XProtect every: enter a number from 0 to 1440.');
  const dlg = await open(page);
  await dlg.getByRole('tab', { name: 'Dashboard' }).click();
  await dlg.getByLabel('Check XProtect every').fill('often');
  await dlg.getByLabel('Check XProtect every').press('Enter');
  await expect(dlg.getByRole('alert')).toHaveText('Check XProtect every: enter a number from 0 to 1440.');
  await expect(dlg.getByLabel('Check XProtect every')).toHaveValue('often');
  await expect(dlg.getByRole('button', { name: 'Save', exact: true })).toBeEnabled();
});

test('a setting that Windows decides cannot be changed', async ({ page }) => {
  const dlg = await open(page);
  await dlg.getByRole('tab', { name: 'Dashboard' }).click();
  await expect(dlg.getByLabel('Keep history for')).toBeDisabled();
  await expect(dlg.getByText('Set by the Windows environment variable HISTORY_DAYS')).toBeVisible();
});

test('choosing Claude asks for a key, and checks it', async ({ page, api }) => {
  const now = () => settings({ AI_PROVIDER: 'anthropic', saved: ['ANTHROPIC_API_KEY'] });
  api.answers['POST /api/settings'] = now;
  api.answers['POST /api/settings/check'] = { models: ['model-1', 'model-2'], found: true };
  const dlg = await open(page);
  await expect(dlg.getByLabel('Run it on')).toBeVisible();
  await expect(dlg.getByLabel('API key')).toBeHidden();
  await dlg.getByLabel('Claude').check();
  await expect(dlg.getByLabel('Run it on')).toBeHidden();
  await dlg.getByLabel('API key', { exact: true }).fill('sk-secret');
  await dlg.getByRole('button', { name: 'Check connection' }).click();
  await expect(dlg.getByText('It works.')).toBeVisible();
  expect(api.sent('POST /api/settings')).toEqual([{ values: { AI_PROVIDER: 'anthropic', ANTHROPIC_API_KEY: 'sk-secret' } }]);
  const key = dlg.getByLabel('API key', { exact: true });
  await expect(key).toHaveValue('');   // never left on the page
  await expect(key).toHaveAttribute('placeholder', 'Saved (leave empty to keep it)');
  expect(await page.locator('#setModels option').count()).toBe(2);

  api.answers['POST /api/settings'] = settings({ AI_PROVIDER: 'anthropic' });
  await dlg.getByRole('button', { name: 'Remove the saved API key' }).click();
  await dlg.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(dlg.getByRole('button', { name: 'Remove the saved API key' })).toBeHidden();
  expect(api.sent('POST /api/settings')[1]).toEqual({ values: { ANTHROPIC_API_KEY: null } });
});

test('offers the built-in model when it is not on this PC', async ({ page, api }) => {
  api.answers['GET /api/model'] = model({ installed: false, up_to_date: false });
  api.answers['POST /api/model/download'] = () => api.answers['GET /api/model'] = model({ installed: false, up_to_date: false, state: 'downloading', done: 0.7e9, total: 1.4e9 });
  const dlg = await open(page);
  await expect(dlg.getByText('The model is not on this PC yet. It is a one-time download of 1.4 GB.')).toBeVisible();
  await dlg.getByRole('button', { name: 'Download' }).click();
  await expect(dlg).toBeHidden();
  await expect(page.locator('#modelBar')).toContainText('Downloading the AI model: 50%');
});

test('fills in a file chosen on the PC', async ({ page, api }) => {
  api.answers['POST /api/settings/browse'] = { path: 'C:\\cert.pfx' };
  const dlg = await open(page);
  await dlg.getByRole('tab', { name: 'Phones' }).click();
  await expect(dlg.getByLabel('Certificate')).toBeHidden();
  await dlg.getByLabel('Let phones open the page').check();
  await dlg.getByRole('button', { name: 'Browse…' }).click();
  await expect(dlg.getByLabel('Certificate')).toHaveValue('C:\\cert.pfx');
  expect(api.sent('POST /api/settings/browse')).toEqual([{ key: 'PHONE_CERTIFICATE' }]);
});

test('another port restarts the app and follows it there', async ({ page, api, baseURL }) => {
  api.answers['POST /api/settings'] = settings({ PORT: '8005' }, { restart: true });
  api.answers['POST /api/settings/restart'] = { url: baseURL };
  const dlg = await open(page);
  await dlg.getByRole('tab', { name: 'General' }).click();
  await dlg.getByLabel('Port of this page').fill('8005');
  await dlg.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(dlg.getByText('needs a restart')).toBeVisible();
  const loaded = page.waitForEvent('load', { timeout: 10000 });
  await dlg.getByRole('button', { name: 'Restart now' }).click();
  await expect(dlg.getByText('Restarting…')).toBeVisible();
  await loaded;
  await expect(dlg).toBeHidden();
});

test('opens from the tray icon, also before there is a connection', async ({ page, api }) => {
  api.answers['GET /api/connection'] = DISCONNECTED;
  await page.goto('/#settings');
  const dlg = page.getByRole('dialog', { name: 'Settings' });
  await expect(dlg.getByText('Which AI to use')).toBeVisible();
  await dlg.getByRole('button', { name: 'Close' }).click();
  const conn = page.getByRole('dialog', { name: 'Connect to XProtect' });
  await expect(conn).toBeVisible();
  await conn.getByRole('button', { name: 'Settings' }).click();
  await expect(dlg).toBeVisible();
});

test('a phone has no settings', async ({ page, api }) => {
  Object.assign(api.answers['GET /api/status'], { phone: { signed_in: true, user: 'LAB\\kim', https: true } });
  await page.goto('/#settings');
  await expect(page.locator('#version')).toHaveText('View only');
  await expect(page.locator('#openSettings')).toBeHidden();
  await expect(page.locator('#setDlg')).toBeHidden();
  expect(api.sent('GET /api/settings')).toEqual([]);
});

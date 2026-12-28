// The Dashboard tab.
const { test, expect, NOW, DISCONNECTED, dashboard, statusCheck, result } = require('./fake-api');

const tile = (page, name) => page.locator('.d-tile').filter({ hasText: name });

test('opens from the tab, and Back returns to the chat', async ({ page }) => {
  await page.goto('/');
  await expect(page.locator('#glance')).toBeVisible();
  await page.getByRole('button', { name: 'Dashboard' }).click();
  await expect(page.getByRole('heading', { name: 'Right now' })).toBeVisible();
  await expect(page.locator('#glance')).toBeHidden();
  await expect(page.locator('#foot')).toBeHidden();
  await page.goBack();
  await expect(page.locator('#foot')).toBeVisible();
  await expect(page.locator('#dashMain')).toBeHidden();
});

test('shows the figures and what needs attention', async ({ page }) => {
  await page.goto('/#dashboard');
  await expect(tile(page, 'Cameras OK')).toContainText('19 of 20');
  await expect(tile(page, 'Cameras OK')).toContainText('1 not OK');
  await expect(tile(page, 'Fullest disk')).toContainText('92%');
  await expect(tile(page, 'Open alarms')).toContainText('2 high priority');
  await expect(tile(page, 'Cameras OK')).toContainText('−1 since yesterday');
  await expect(tile(page, 'Open alarms')).toContainText('Same as yesterday');
  await expect(page.locator('.d-summary')).toHaveText('● 3 problems▲ 1 warning');
  await expect(page.locator('.d-ring')).toContainText('95%');
  const rows = page.locator('.d-attention li');
  await expect(rows).toHaveCount(4);
  await expect(rows.nth(0)).toContainText('Loading dock');
  await expect(rows.nth(0)).toContainText('3 hours ago');
  await expect(rows.nth(1)).toContainText('2 open alarms');
  await expect(rows.nth(2)).toContainText('92% full');
  await expect(rows.nth(3)).toContainText('3 cameras');
  await expect(page.locator('#dashAge')).toHaveText('Updated 4 minutes ago');
});

test('says so when nothing needs attention', async ({ page, api }) => {
  const data = statusCheck({ cameras_ok: 20, problems: [], disks: [], alarms: [] });
  api.answers['GET /api/dashboard'] = dashboard(168, { data, retention: { enabled: false } });
  await page.goto('/#dashboard');
  await expect(page.getByText('Nothing right now.')).toBeVisible();
  await expect(page.locator('.d-head .d-pill')).toHaveText('✓ All good');
});

test('does not say all good when disks or alarms could not be read', async ({ page, api }) => {
  const over = { cameras_ok: 20, problems: [], disks: [], disk_pct: null, disks_unread: ['REC01'], disk_errors: [{ recorder: 'REC01', why: 'REC01 does not answer' }], alarms: null };
  api.answers['GET /api/dashboard'] = dashboard(168, { data: statusCheck(over), retention: { enabled: false } });
  await page.goto('/#dashboard');
  await expect(page.locator('.d-head .d-pill')).toHaveText('No problems found, not everything checked');
  await expect(page.locator('.d-attention')).toContainText('Not checked: the disks of REC01 (REC01 does not answer); open alarms.');
  await expect(tile(page, 'Fullest disk')).toContainText('Disks could not be read');
  await expect(tile(page, 'Open alarms')).toContainText('Alarms could not be read');
});

test('shows storage from XProtect when the disks could not be read', async ({ page, api }) => {
  const storages = [{ recorder: 'REC01', name: 'Local', available: true, used_gb: 3588.2, size_gb: 5000, pct: 72 }, { recorder: 'REC02', name: 'Archive', available: false, used_gb: 0, size_gb: 0, pct: null }];
  api.answers['GET /api/dashboard'] = dashboard(168, { data: statusCheck({ disks: [], disk_pct: null, disks_unread: ['REC01'], storages }) });
  await page.goto('/#dashboard');
  await expect(tile(page, 'Fullest storage')).toContainText('72% of its limit');
  await expect(tile(page, 'Fullest storage')).toContainText('3.5 TB of 4.9 TB');
  await expect(tile(page, 'Fullest storage')).not.toHaveClass(/warn|bad/);   // nearly full is normal
  await expect(page.locator('.d-server').filter({ hasText: 'REC01' })).toContainText('Storage Local3.5 TB of 4.9 TB');
  await expect(page.locator('.d-attention')).toContainText('Storage Archive on REC02');
});

test('each recording server has a card, the ones with problems first', async ({ page, api }) => {
  const servers = [...Array.from({ length: 9 }, (_, i) => ({ name: `OK${i}`, up: true, ok: 2, total: 2, recording: 1 })), { name: 'DOWN', up: false, ok: null, total: null, recording: null }];
  api.answers['GET /api/dashboard'] = dashboard(168, { yesterday: null, data: statusCheck({ servers, recorders: 10, recorders_up: 9, cameras: 18, cameras_ok: 18, unchecked: ['DOWN'], problems: [], disks: [{ recorder: 'OK3', name: 'D:', pct: 80 }] }) });
  await page.goto('/#dashboard');
  const cards = page.locator('.d-server');
  await expect(cards).toHaveCount(8);
  await expect(cards.nth(0)).toContainText('Not answering');
  await expect(cards.nth(1)).toContainText('OK3');
  await expect(page.locator('.d-legend')).toContainText('Server not answering2');
  await expect(page.locator('.d-delta')).toHaveCount(0);   // no history from yesterday yet
  await page.getByRole('button', { name: 'Show all 10' }).click();
  await expect(cards).toHaveCount(10);
});

test('a long list of problems is cut short until asked for', async ({ page, api }) => {
  const problems = Array.from({ length: 9 }, (_, i) => ({ id: `c${i}`, name: `Camera ${i}`, issue: 'No connection', recorder: 'REC01' }));
  api.answers['GET /api/dashboard'] = dashboard(168, { data: statusCheck({ problems, cameras_ok: 11, disks: [], alarms: [] }) });
  await page.goto('/#dashboard');
  await expect(page.locator('.d-attention li')).toHaveCount(6);
  await page.getByRole('button', { name: 'Show all 10' }).click();
  await expect(page.locator('.d-attention li')).toHaveCount(10);
});

test('the period and the numbers can be changed', async ({ page, api }) => {
  await page.goto('/#dashboard');
  await expect(page.getByRole('button', { name: 'Last 7 days' })).toHaveAttribute('aria-pressed', 'true');
  await page.getByRole('button', { name: 'Last 24 hours' }).click();
  await expect(page.getByRole('button', { name: 'Last 24 hours' })).toHaveAttribute('aria-pressed', 'true');
  expect(api.calls.filter(c => c.key === 'GET /api/dashboard').pop().query.hours).toBe('24');
  await page.getByRole('button', { name: 'Show the numbers' }).click();
  await expect(page.locator('.d-numbers tbody tr')).toHaveCount(11);   // the gap is left out
});

test('pointing at a chart shows the value, and the gap stays a gap', async ({ page }) => {
  await page.goto('/#dashboard');
  const plot = page.locator('.d-plot').first();
  await expect(plot.locator('svg path[fill=none]')).toHaveCount(2);   // one line on each side of the gap
  await plot.scrollIntoViewIfNeeded();
  const box = await plot.boundingBox();
  await page.mouse.move(box.x + box.width - 1, box.y + 50);
  await expect(plot.locator('.d-tip')).toContainText('20 of 20');
  await page.mouse.move(box.x + box.width * 4 / 11, box.y + 50);
  await expect(plot.locator('.d-tip')).toContainText('No checks');
  await page.mouse.move(box.x, box.y - 100);
  await expect(plot.locator('.d-tip')).toHaveCount(0);
});

test('a tile runs its report in the chat', async ({ page, api }) => {
  api.answers['POST /api/chat'] = { explanation: 'Health.', powershell_code: 'Get-Health', requires_approval: false, result: result() };
  await page.goto('/#dashboard');
  await expect(page.locator('#status')).toContainText('Connected to Lab');
  await tile(page, 'Cameras OK').click();
  await expect(page.locator('.output')).toBeVisible();
  expect(api.sent('POST /api/chat')[0].report).toBe('health');
});

test('without a connection it offers to connect', async ({ page, api }) => {
  api.answers['GET /api/connection'] = DISCONNECTED;
  api.answers['GET /api/glance'] = api.answers['GET /api/dashboard'] = { enabled: true, connected: false, running: false, data: null, age: null, error: '', server: null };
  await page.goto('/#dashboard');
  await expect(page.locator('#connDlg')).toBeVisible();
  await expect(page.locator('#dash')).toContainText('Connect to an XProtect server');
});

test('a new installation says the history has yet to grow', async ({ page, api }) => {
  const d = dashboard(168);
  d.history.first = NOW - 3600;
  d.history.points.forEach((p, i) => { if (i < 11) p.ok = p.total = p.disk = null; });
  api.answers['GET /api/dashboard'] = d;
  await page.goto('/#dashboard');
  await expect(page.getByText(/History starts .* It grows while/)).toBeVisible();
});

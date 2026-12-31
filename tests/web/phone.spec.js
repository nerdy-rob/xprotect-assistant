// The page on a phone: hidden code, tables as cards, and the home screen icon.
const { test, expect, result } = require('./fake-api');

// Real Format-Table output: number columns are lined up on the right, and names and headings hold spaces
const table = [
  '  Id Name     Recording server     Used At                  Note',
  '  -- ----     ----------------     ---- --                  ----',
  '1000 Camera 1 REC 01           12345.50 01/01/2027 19:39:18 a b',
  '2000 Camera 2 REC 01              91.00 01/02/2027 19:39:18',
  '3000 Camera 3 REC 01           37036.50 01/03/2027 19:39:18 a b'];
const report = stdout => ({ explanation: 'All cameras.', powershell_code: 'Get-VmsCamera', requires_approval: false, result: result({ stdout }) });
const change = { explanation: 'Disables one camera.', powershell_code: 'Set-VmsCamera -Enabled $false', requires_approval: true, approval_id: 'a1' };

async function ask(page) {
  await page.getByPlaceholder('Describe what you want to do in XProtect').fill('go');
  await page.getByRole('button', { name: 'Send' }).click();
  await expect(page.locator('.msg-bot').last()).toBeVisible();
}

test('hides the code of a read-only script until asked for', async ({ page, api }) => {
  api.answers['POST /api/chat'] = report('ok');
  await page.goto('/');
  await ask(page);
  const code = page.locator('.code-card pre');
  await expect(code).toBeHidden();
  await expect(page.getByRole('button', { name: 'Copy' })).toBeHidden();
  await page.getByRole('button', { name: 'See code' }).click();
  await expect(code).toHaveText('Get-VmsCamera');
  await page.getByRole('button', { name: 'Hide code' }).click();
  await expect(code).toBeHidden();
});

test('shows the code of a change until it is approved, and again if it could not run', async ({ page, api }) => {
  let answer;
  api.answers['POST /api/chat'] = change;
  api.answers['POST /api/execute'] = () => new Promise(done => { answer = done; });
  await page.goto('/');
  await ask(page);
  const code = page.locator('.code-card pre'), approve = page.locator('button.approve');
  await expect(code).toBeVisible();
  await approve.click();
  await expect(approve).toHaveText('Running…');
  await expect(code).toBeHidden();
  await expect.poll(() => !!answer).toBe(true);
  answer({ __status: 502, detail: 'No connection.' });
  await expect(page.locator('.error')).toHaveText('No connection.');
  await expect(code).toBeVisible();
});

test('on a wide screen a table stays as text', async ({ page, api }) => {
  api.answers['POST /api/chat'] = report('\n' + table.join('\n') + '\n\n');
  await page.goto('/');
  await ask(page);
  await expect(page.locator('.output .as-text')).toBeVisible();
  expect(await page.locator('.output .as-text').textContent()).toBe(table.join('\n'));   // the first heading keeps its place
  await expect(page.locator('.card').first()).toBeHidden();
  await expect(page.getByRole('button', { name: 'Show as text' })).toBeHidden();
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

  test('shows each row of a table as a card, and as text when asked', async ({ page, api }) => {
    api.answers['POST /api/chat'] = report('3 cameras\r\n\r\n' + table.join('\r\n') + '\r\n\r\nDone.');
    await page.goto('/');
    await ask(page);
    const cards = page.locator('.card');
    await expect(cards).toHaveCount(3);
    await expect(cards.nth(1).locator('b')).toHaveText('Camera 2');
    expect(await cards.nth(1).locator('dt').allTextContents()).toEqual(['Id', 'Recording server', 'Used', 'At']);   // no empty Note
    expect(await cards.nth(1).locator('dd').allTextContents()).toEqual(['2000', 'REC 01', '91.00', '01/02/2027 19:39:18']);
    await expect(page.locator('.as-cards pre')).toHaveText(['3 cameras', 'Done.']);
    await page.getByRole('button', { name: 'Show as text' }).click();
    await expect(page.locator('.as-text')).toBeVisible();
    await expect(cards.first()).toBeHidden();
    // Nothing makes the page itself wider than the screen
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  });

  test('leaves most of the screen to the answer, and shows what needs attention first', async ({ page }) => {
    await page.goto('/');
    await expect(page.locator('#status')).toContainText('Connected to Lab');
    await expect(page.locator('#glance .bad')).toBeInViewport();
    expect((await page.locator('#scroller').boundingBox()).height).toBeGreaterThan(844 * .6);
  });

  test('a long table starts with 50 cards, and the answer is read from its top', async ({ page, api }) => {
    api.answers['POST /api/chat'] = report(['Count Name', '----- ----', ...Array.from({ length: 120 }, (_, i) => `${String(i + 1).padStart(5)} Camera ${i + 1}`)].join('\n'));
    await page.goto('/');
    await ask(page);
    await expect(page.locator('.card')).toHaveCount(50);
    await expect(page.locator('.msg-user')).toBeInViewport();
    await expect(page.getByPlaceholder('Describe what you want to do in XProtect')).not.toBeFocused();   // the keyboard stays away
    await page.getByRole('button', { name: 'Show all 120 rows' }).click();
    await expect(page.locator('.card')).toHaveCount(120);
  });

  test('a table it cannot read for certain stays text', async ({ page, api }) => {
    api.answers['POST /api/chat'] = report('Name Count\n---- -----\nGate one two\nDockyard 12');
    await page.goto('/');
    await ask(page);
    await expect(page.locator('.card')).toHaveCount(0);
    await expect(page.locator('.output pre')).toContainText('Dockyard 12');
  });
});

test('has what a phone needs for a home screen icon', async ({ page, request }) => {
  await page.goto('/');
  const manifest = await (await request.get(await page.locator('link[rel=manifest]').getAttribute('href'))).json();
  const icons = [await page.locator('link[rel=apple-touch-icon]').getAttribute('href'), ...manifest.icons.map(i => i.src)];
  for (const i of icons) expect((await request.get(i)).status(), i).toBe(200);
});

// ---- served to a phone by PhoneServer.cs
const SIGNED_OUT = { phone: { signed_in: false, user: null, https: false } };
const servedToPhone = (api, https = false) => {
  // Only what PhoneServer.cs has. Any other call fails the test (see fake-api.js).
  for (const k of Object.keys(api.answers)) if (!/status|connection|reports|glance|dashboard|options/.test(k) || k.includes('retention')) delete api.answers[k];
  const full = api.answers['GET /api/status'];
  const state = { in: false };
  api.answers['GET /api/status'] = () => state.in ? { ...full, phone: { signed_in: true, user: 'LAB\\kim', https } } : { phone: { ...SIGNED_OUT.phone, https } };
  return state;
};

test.describe('served to a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true });

  test('asks to sign in, warns without HTTPS, and is view only after that', async ({ page, api }) => {
    const state = servedToPhone(api);
    api.answers['POST /api/phone/signin'] = { __status: 401, detail: 'The user name or password was not accepted.' };
    await page.goto('/');
    const dlg = page.getByRole('dialog', { name: 'Sign in' });
    await expect(dlg).toContainText('not encrypted');
    expect(api.calls.every(c => c.key === 'GET /api/status')).toBe(true);   // nothing else before the sign-in
    await dlg.getByLabel('User name').fill('LAB\\kim');
    await dlg.getByLabel('Password').fill('wrong');
    await dlg.getByRole('button', { name: 'Sign in' }).click();
    await expect(dlg.getByRole('alert')).toHaveText('The user name or password was not accepted.');
    await expect(dlg.getByLabel('Password')).toHaveValue('');

    api.answers['POST /api/phone/signin'] = () => { state.in = true; return { signed_in: true }; };
    await dlg.getByLabel('Password').fill('right');
    await dlg.getByRole('button', { name: 'Sign in' }).click();
    await expect(page.locator('#status')).toContainText('LAB\\kim');
    await expect(dlg).toBeHidden();
    expect(api.sent('POST /api/phone/signin')[1]).toEqual({ username: 'LAB\\kim', password: 'right', basic: false });
    await expect(page.locator('#version')).toHaveText('View only');
    await expect(page.getByText('this is view only on a phone', { exact: false })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Scheduled reports' })).toHaveCount(0);

    api.answers['POST /api/chat'] = { explanation: 'Answer.', powershell_code: 'Set-VmsCamera', requires_approval: false, result: null, not_run: 'This is view only on a phone.' };
    await ask(page);
    await expect(page.locator('.code-card')).toContainText('Not run');
    await expect(page.locator('.code-card .reasons')).toHaveText('This is view only on a phone.');
    await expect(page.locator('button.approve')).toHaveCount(0);

    await page.getByRole('button', { name: 'Dashboard' }).click();
    await expect(page.locator('#dash')).toContainText('Loading dock');
    await expect(page.locator('#dash')).toContainText('The history is on the PC');

    api.answers['POST /api/phone/signout'] = () => { state.in = false; return { signed_in: false }; };
    await page.getByRole('button', { name: 'Sign out' }).click();
    await expect(dlg).toBeVisible();
  });

  test('does not warn over HTTPS', async ({ page, api }) => {
    servedToPhone(api, true);
    await page.goto('/');
    await expect(page.getByRole('dialog', { name: 'Sign in' })).toBeVisible();
    await expect(page.locator('#phonePlain')).toBeHidden();
  });
});

test('the PC shows that phone access is on, and can sign the phones out', async ({ page, api }) => {
  api.answers['GET /api/phones'] = { on: true, error: '', https: false, signed_in: 1, addresses: ['http://192.0.2.5:8001'] };
  api.answers['POST /api/phones/signout'] = () => { api.answers['GET /api/phones'].signed_in = 0; return {}; };
  await page.goto('/');
  await expect(page.locator('#phoneBar')).toContainText('Phone access is on (not encrypted): http://192.0.2.5:8001. Signed in: 1.');
  await page.getByRole('button', { name: 'Sign all phones out' }).click();
  await expect(page.locator('#phoneBar')).toContainText('Signed in: 0.');
});

/** What a phone's camera would read from the code on the screen. */
async function scan(page, id) {
  const png = (await page.locator(`#${id}`).screenshot()).toString('base64');
  return page.evaluate(async src => {
    const img = new Image();
    img.src = src;
    await img.decode();
    const c = Object.assign(document.createElement('canvas'), { width: img.width, height: img.height }), g = c.getContext('2d');
    g.drawImage(img, 0, 0);
    const found = jsQR(g.getImageData(0, 0, c.width, c.height).data, c.width, c.height);
    return found && found.data;
  }, 'data:image/png;base64,' + png);
}

test('the PC shows a QR code of the page and one with the connection details', async ({ page, api }) => {
  api.answers['GET /api/phones'] = { on: true, error: '', https: false, signed_in: 0, addresses: ['http://192.0.2.5:8001', 'http://198.51.100.7:8001'] };
  api.answers['GET /api/connection'] = { ...api.answers['GET /api/connection'], auth: 'basic', recent: [{ profile: 'lab', auth: 'basic', username: 'viewer' }] };
  await page.goto('/');
  await page.addScriptTag({ path: require.resolve('jsqr') });
  await page.getByRole('button', { name: 'Show QR codes' }).click();
  const dlg = page.getByRole('dialog', { name: 'Open on a phone' });
  await expect(dlg.getByLabel('User name')).toHaveValue('viewer');
  expect(await scan(page, 'qrPage')).toBe('http://192.0.2.5:8001/');
  expect(await scan(page, 'qrSignIn')).toBe('http://192.0.2.5:8001/#user=viewer&kind=basic');
  await dlg.getByLabel('Address of this PC').selectOption('http://198.51.100.7:8001');
  await dlg.getByLabel('User name').fill('LAB\\Zoë & co');
  await dlg.getByLabel('Kind of account').selectOption('windows');
  expect(await scan(page, 'qrPage')).toBe('http://198.51.100.7:8001/');
  const link = new URL(await scan(page, 'qrSignIn'));
  expect(Object.fromEntries(new URLSearchParams(link.hash.slice(1)))).toEqual({ user: 'LAB\\Zoë & co', kind: 'windows' });
  await dlg.getByLabel('User name').fill('');
  await expect(page.locator('#qrSignIn')).toContainText('Enter a user name');
});

test('the connection details fill in the sign-in, but not the password', async ({ page, api }) => {
  servedToPhone(api);
  await page.goto('/#user=LAB%5CZo%C3%AB+%26+co&kind=basic');
  const dlg = page.getByRole('dialog', { name: 'Sign in' });
  await expect(dlg.getByLabel('User name')).toHaveValue('LAB\\Zoë & co');
  await expect(dlg.getByLabel('Milestone basic user')).toBeChecked();
  await expect(dlg.getByLabel('Password')).toHaveValue('');
  await expect(dlg.getByLabel('Password')).toBeFocused();
  expect(api.calls.every(c => c.key === 'GET /api/status')).toBe(true);   // filled in, not signed in
});

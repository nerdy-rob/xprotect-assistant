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

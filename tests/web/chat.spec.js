// Asking for something, approving a script, and what a result offers.
const fs = require('fs');
const { test, expect, result, fail, CONNECTED } = require('./fake-api');

const readOnly = over => ({ explanation: 'All cameras.', powershell_code: 'Get-VmsCamera', requires_approval: false, result: result(), ...over });
const change = { explanation: 'Disables one camera.', powershell_code: 'Set-VmsCamera -Enabled $false', requires_approval: true, approval_id: 'a1',
  preview: { stdout: 'Front gate: enabled -> disabled', stderr: '' } };

async function ask(page, text) {
  await page.getByPlaceholder('Describe what you want to do in XProtect').fill(text);
  await page.keyboard.press('Enter');
}

test('runs a read-only script and shows its output', async ({ page, api }) => {
  api.answers['POST /api/chat'] = readOnly();
  await page.goto('/');
  await ask(page, 'list all cameras');
  await expect(page.locator('.msg-user')).toHaveText('list all cameras');
  await expect(page.getByText('Read-only. Ran automatically')).toBeVisible();
  await expect(page.locator('.output')).toContainText('Camera 1');
  await expect(page.getByRole('button', { name: 'Approve & Execute' })).toHaveCount(0);

  // The next question carries the script and its output
  await ask(page, 'and the second one?');
  await expect(page.locator('.msg-bot')).toHaveCount(2);
  const { messages } = api.sent('POST /api/chat')[1];
  expect(messages.map(m => m.role)).toEqual(['user', 'assistant', 'user']);
  expect(messages[1].content).toContain('Get-VmsCamera');
  expect(messages[1].content).toContain('Camera 2');
});

test('Shift+Enter makes a new line instead of sending', async ({ page, api }) => {
  await page.goto('/');
  const box = page.getByPlaceholder('Describe what you want to do in XProtect');
  await box.fill('one');
  await box.press('Shift+Enter');
  await expect(box).toHaveValue('one\n');
  expect(api.sent('POST /api/chat')).toEqual([]);
});

test('a change waits for approval and runs once approved', async ({ page, api }) => {
  api.answers['POST /api/chat'] = change;
  api.answers['POST /api/execute'] = result({ stdout: 'Done.' });
  await page.goto('/');
  await ask(page, 'disable the front gate');
  await expect(page.getByText('Changes your system. Approval needed')).toBeVisible();
  await expect(page.locator('pre.preview')).toHaveText('Front gate: enabled -> disabled');
  expect(api.sent('POST /api/execute')).toEqual([]);   // nothing runs by itself

  await page.getByRole('button', { name: 'Approve & Execute' }).click();
  await expect(page.locator('.output')).toContainText('Done.');
  await expect(page.getByRole('button', { name: 'Approve & Execute' })).toHaveCount(0);
  expect(api.sent('POST /api/execute')).toEqual([{ approval_id: 'a1' }]);
});

test('a discarded change is never run', async ({ page, api }) => {
  api.answers['POST /api/chat'] = change;
  await page.goto('/');
  await ask(page, 'disable the front gate');
  await page.getByRole('button', { name: 'Discard' }).click();
  await expect(page.getByText('Discarded. Nothing was run.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Approve & Execute' })).toHaveCount(0);
  expect(api.sent('POST /api/execute')).toEqual([]);
});

test('a failed question can be asked again without being sent twice', async ({ page, api }) => {
  api.answers['POST /api/chat'] = fail(502, 'The AI did not answer.');
  await page.goto('/');
  await ask(page, 'list all cameras');
  await expect(page.locator('.error')).toHaveText('The AI did not answer.');
  api.answers['POST /api/chat'] = readOnly();
  await ask(page, 'list all cameras');
  await expect(page.locator('.output')).toBeVisible();
  expect(api.sent('POST /api/chat')[1].messages).toHaveLength(1);
});

test('asks which camera when several match', async ({ page, api }) => {
  api.answers['POST /api/chat'] = call => call.body.target_token ? readOnly()
    : { choose: { question: 'Which camera?', options: [{ label: 'Gate 1', detail: 'REC01', token: 't1' }, { label: 'Gate 2', detail: 'REC02', token: 't2' }] } };
  await page.goto('/');
  await ask(page, 'show the gate');
  await page.getByRole('button', { name: 'Gate 2' }).click();
  await expect(page.locator('.output')).toBeVisible();
  expect(api.sent('POST /api/chat')[1].target_token).toBe('t2');
  await expect(page.getByRole('button', { name: 'Gate 1' })).toBeDisabled();
});

test('names and output from XProtect are shown as text, never as HTML', async ({ page, api }) => {
  const bad = '<img src=x onerror="window.hacked = true">';
  api.answers['POST /api/chat'] = readOnly({ explanation: bad, result: result({ stdout: bad, stderr: bad,
    charts: [{ kind: 'bar', title: bad, unit: '', items: [{ group: bad, label: bad, detail: bad, value: 1 }], notes: [bad] }] }) });
  await page.goto('/');
  await ask(page, bad);
  await expect(page.locator('.output .chart h3')).toHaveText(bad);
  await expect(page.locator('#chat img')).toHaveCount(0);
  expect(await page.evaluate(() => window.hacked)).toBeUndefined();
});

test.describe('a result with a chart and a file', () => {
  const chart = { kind: 'capacity', title: 'Recorder disks', unit: 'GB', notes: [], items: [
    { group: 'REC01', label: 'D:', detail: 'Data, fast', used: 950, total: 1000 }, { group: 'REC01', label: 'E:', detail: '', used: null, total: 500 }] };

  test.beforeEach(async ({ page, api }) => {
    api.answers['POST /api/chat'] = readOnly({ result: result({ charts: [chart], files: [{ name: 'disks.csv', url: '/api/download/abc/disks.csv', rows: 2, size: 80 }] }) });
    await page.goto('/');
    await ask(page, 'disk usage');
    await expect(page.locator('.chart')).toBeVisible();
  });

  test('draws the chart and links the file', async ({ page }) => {
    await expect(page.locator('.chart-row').first()).toContainText('950 of 1,000 GB (95%)');
    await expect(page.locator('.chart-fill.full')).toHaveCount(1);
    await expect(page.locator('.chart-row').nth(1)).toContainText('used unknown');
    await expect(page.locator('.downloads a')).toHaveAttribute('href', '/api/download/abc/disks.csv');
    await expect(page.locator('.downloads a')).toContainText('2 rows');
  });

  test('saves the chart as CSV and as an image', async ({ page }) => {
    let [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'CSV' }).click()]);
    expect(file.suggestedFilename()).toMatch(/^recorder-disks_.*\.csv$/);
    expect(fs.readFileSync(await file.path(), 'utf8')).toBe('\ufeffGroup,Name,Detail,Used (GB),Total (GB),Used %\r\nREC01,D:,"Data, fast",950,1000,95\r\nREC01,E:,,,500,');
    [file] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: 'PNG' }).click()]);
    expect(fs.readFileSync(await file.path()).subarray(1, 4).toString()).toBe('PNG');
  });

  test('opens a light print view that keeps the page\'s chart styles', async ({ page, context }) => {
    await context.addInitScript(() => { window.print = () => { window.printed = true; }; });
    const [print] = await Promise.all([page.waitForEvent('popup'), page.getByRole('button', { name: 'Save as PDF' }).click()]);
    await expect(print.locator('h1')).toHaveText('All cameras.');
    await expect(print.locator('.chart-row').first()).toHaveCSS('display', 'grid');
    await expect(print.locator('.chart-fill')).toHaveCSS('background-color', 'rgb(229, 35, 67)');
    await expect(print.locator('body')).toHaveCSS('background-color', 'rgb(255, 255, 255)');
    await expect(print.locator('.chart-tools')).toBeHidden();
  });
});

test('connecting to another server starts a new conversation', async ({ page, api }) => {
  api.answers['POST /api/chat'] = readOnly();
  api.answers['POST /api/connect'] = { ...CONNECTED, profile: 'other', name: 'Other' };
  await page.goto('/');
  await ask(page, 'list all cameras');
  await expect(page.locator('.output')).toBeVisible();
  await page.getByRole('button', { name: 'Change' }).click();
  await page.getByRole('button', { name: 'Connect', exact: true }).click();
  await expect(page.locator('.msg-user')).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'What do you want to do in XProtect?' })).toBeVisible();
});

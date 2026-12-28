// Quick reports and their forms, saved reports, scheduled reports and the email settings.
const { test, expect, NOW, result, fail, reports } = require('./fake-api');

const ran = { explanation: 'Report.', powershell_code: 'Get-Report', requires_approval: false, result: result() };
const label = id => reports.reports.find(r => r.id === id).label;
const all = page => page.getByRole('button', { name: 'All reports and actions…' }).click();
const pick = (page, id) => page.locator('#repGroups .rep-item').filter({ hasText: label(id) }).first().click();

test.beforeEach(async ({ page, api }) => {
  api.answers['POST /api/chat'] = ran;
  await page.goto('/');
  await expect(page.locator('#status')).toContainText('Connected to Lab');
});

test('the bar shows the pinned reports and the window shows them all', async ({ page }) => {
  for (const r of reports.reports.filter(x => x.pinned)) await expect(page.locator('#quick').getByRole('button', { name: r.label, exact: true })).toBeVisible();
  await all(page);
  await expect(page.locator('#repGroups .rep-item')).toHaveCount(reports.reports.length);
  await expect(page.locator('#repGroups .tag-change')).toHaveCount(reports.reports.filter(r => r.changes).length);
});

test('a report without choices runs straight away', async ({ page, api }) => {
  await all(page);
  await pick(page, 'recorders');
  await expect(page.locator('.output')).toBeVisible();
  await expect(page.locator('#repDlg')).toBeHidden();
  expect(api.sent('POST /api/chat')[0]).toMatchObject({ report: 'recorders', params: {} });
});

test('a report form needs its required choices and sends them', async ({ page, api }) => {
  await all(page);
  await pick(page, 'playback');
  const form = page.locator('#repForm');
  await expect(form.getByLabel('Camera')).toBeEnabled();
  await form.getByRole('button', { name: 'Run' }).click();
  await expect(form).toBeVisible();   // the browser points at the empty box
  expect(api.sent('POST /api/chat')).toEqual([]);
  await form.getByLabel('Camera').selectOption('Front gate');
  await form.getByLabel('Period').selectOption('Last 7 days');
  await form.getByRole('button', { name: 'Run' }).click();
  await expect(page.locator('.output')).toBeVisible();
  expect(api.sent('POST /api/chat')[0]).toMatchObject({ report: 'playback', params: { camera: 'cam-2', camera__label: 'Front gate', hours: '168' } });
});

test('says so when a list of choices cannot be loaded', async ({ page, api }) => {
  api.answers['GET /api/options/camera'] = fail(502, 'XProtect did not answer.');
  await all(page);
  await pick(page, 'playback');
  await expect(page.locator('#repError')).toHaveText('XProtect did not answer.');
  await expect(page.locator('#repForm').getByLabel('Camera')).toContainText('Could not load the list');
});

test('an action that changes XProtect says so and cannot be saved', async ({ page }) => {
  await all(page);
  await pick(page, 'new_role');
  await expect(page.locator('#repChanges')).toBeVisible();
  await expect(page.locator('#repGo')).toHaveText('Prepare');
  await expect(page.locator('#repSave')).toBeHidden();
});

test('a report can be saved with its choices, run again after a reload, and deleted', async ({ page, api }) => {
  await all(page);
  await pick(page, 'open_alarms');
  await page.locator('#repForm').getByLabel('State').selectOption('New');
  await page.locator('#repSaveName').fill('New alarms');
  await page.locator('#repSaveBtn').click();
  await expect(page.locator('.saved-item')).toContainText('New alarms');
  await page.reload();
  await expect(page.locator('#status')).toContainText('Connected to Lab');
  await all(page);
  await page.locator('.saved-item .rep-item').click();
  await expect(page.locator('.output')).toBeVisible();
  expect(api.sent('POST /api/chat')[0]).toMatchObject({ report: 'open_alarms', params: { state: '1' } });
  await all(page);
  await page.getByRole('button', { name: 'Delete "New alarms"' }).click();
  await expect(page.locator('.saved-item')).toHaveCount(0);
});

test.describe('scheduled reports', () => {
  const row = { id: 's1', report: 'recorders', report_label: 'Recording servers', enabled: true, when: 'Every day at 07:00', shown: [], server: 'Lab',
    folder: 'C:\\Reports', email_to: [], running: false, next_run: NOW + 3600, last_run: null };

  test('the wizard goes from report to saved schedule', async ({ page, api }) => {
    api.answers['POST /api/schedules'] = () => { api.answers['GET /api/schedules'] = { schedules: [row], default_folder: 'C:\\Reports', start_with_windows: true }; return {}; };
    await page.getByRole('button', { name: 'Scheduled reports…' }).click();
    await expect(page.locator('#schItems')).toContainText('No scheduled reports yet');
    await page.getByRole('button', { name: 'New schedule' }).click();
    const wiz = page.locator('#schWizard'), next = page.locator('#schNext');
    await expect(wiz.locator('.rep-item')).toHaveCount(reports.reports.filter(r => !r.changes).length);   // nothing that changes XProtect
    await wiz.locator('.rep-item').filter({ hasText: label('playback') }).first().click();
    await wiz.getByLabel('Camera').selectOption('Loading dock');
    await next.click();
    await expect(wiz.getByLabel('Folder')).toHaveValue('C:\\Reports');
    await wiz.getByLabel('Folder').fill('');
    await next.click();
    await expect(page.locator('#schError')).toHaveText('Choose a folder.');
    await wiz.getByLabel('Folder').fill('D:\\Weekly');
    await next.click();
    await wiz.getByLabel('Repeat').selectOption('Once a week');
    await wiz.getByLabel(/^Day/).selectOption('Friday');
    await wiz.getByLabel('Time').fill('18:15');
    await next.click();
    await expect(wiz.locator('.sch-review')).toContainText('Every Friday at 18:15');
    await next.click();
    await expect(page.locator('.sch-row')).toContainText('Recording servers');
    expect(api.sent('POST /api/schedules')).toEqual([expect.objectContaining({ report: 'playback', folder: 'D:\\Weekly', email_to: '', start_with_windows: true,
      frequency: { kind: 'weekly', time: '18:15', day: 5, every: 4 }, params: expect.objectContaining({ camera: 'cam-1' }) })]);
  });

  test('deleting asks once more', async ({ page, api }) => {
    api.answers['GET /api/schedules'].schedules = [row];
    api.answers['POST /api/schedules/s1/delete'] = () => { api.answers['GET /api/schedules'].schedules = []; return {}; };
    await page.getByRole('button', { name: 'Scheduled reports…' }).click();
    await page.getByRole('button', { name: 'Delete' }).click();
    expect(api.sent('POST /api/schedules/s1/delete')).toHaveLength(0);
    await page.getByRole('button', { name: 'Click again to delete' }).click();
    await expect(page.locator('#schItems')).toContainText('No scheduled reports yet');
  });

  test('a schedule asked for in the chat opens the wizard filled in', async ({ page, api }) => {
    api.answers['POST /api/chat'] = { explanation: 'Check the schedule.', powershell_code: '', requires_approval: false,
      schedule: { report: 'camera_report', frequency: { kind: 'weekly', time: '07:00', day: 1, every: 4 }, folder: 'D:\\Reports', email_to: '' } };
    await page.getByPlaceholder('Describe what you want to do in XProtect').fill('every Monday at 7 save the camera report to D:\\Reports');
    await page.keyboard.press('Enter');
    await expect(page.locator('.sch-review')).toContainText('Every Monday at 07:00');
    await expect(page.locator('.sch-review')).toContainText('D:\\Reports');
  });

  test('the saved email key is never shown, and a blank box keeps it', async ({ page, api }) => {
    Object.assign(api.answers['GET /api/email'], { configured: true, key_set: true, sender: 'reports@example.com', sender_name: 'XPA' });
    api.answers['POST /api/email'] = {};
    await page.getByRole('button', { name: 'Scheduled reports…' }).click();
    await page.getByRole('button', { name: 'Email settings…' }).click();
    await expect(page.locator('#emSender')).toHaveValue('reports@example.com');
    await expect(page.locator('#emKey')).toHaveValue('');
    await expect(page.locator('#emKey')).toHaveAttribute('placeholder', /leave blank to keep it/);
    await page.locator('#emName').fill('Control room');
    await page.locator('#emSave').click();
    await expect(page.locator('#schList')).toBeVisible();
    expect(api.sent('POST /api/email')).toEqual([{ sender: 'reports@example.com', sender_name: 'Control room', api_key: '' }]);
  });
});

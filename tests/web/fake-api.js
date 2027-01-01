// A pretend app for the page to talk to, so the tests need no XProtect, PowerShell or AI model.
// Each test changes `api.answers` before or after opening the page and reads what the page sent from `api.calls`.
// The report list is the real one (data/reports.json), so a changed report shows up here too.
const base = require('@playwright/test');
const catalog = require('../../data/reports.json');

const NOW = Math.floor(Date.now() / 1000);
const APP_URL = 'http://127.0.0.1:8000';

const reports = {
  groups: catalog.groups,
  reports: catalog.reports.map(r => ({
    id: r.id, label: r.label, group: r.group, pinned: !!r.pinned, changes: !!r.changes, direct: !!r.direct, explanation: r.explanation,
    params: (r.params || []).map(p => ({ ...p, ...(p.default_app_url ? { default: APP_URL } : {}) })),
  })),
};

/** What a script run returns (PsResult.ToJson). */
const result = (over = {}) => ({ stdout: 'Camera 1\nCamera 2', stderr: '', exit_code: 0, timed_out: false, duration: 1.2, images: [], charts: [], files: [], ...over });

/** One status check, with one camera and one disk that need attention. */
const statusCheck = (over = {}) => ({
  cameras: 20, cameras_enabled: 20, cameras_ok: 19, recording: 12, recording_off: 0, recorders: 2, recorders_up: 2, errors: [],
  disk_pct: 92, disk_name: 'REC01 D:', disks: [{ recorder: 'REC01', name: 'D:', pct: 92 }, { recorder: 'REC02', name: 'D:', pct: 40 }], disks_unread: [], disk_errors: [], storages: [],
  servers: [{ name: 'REC01', up: true, ok: 9, total: 10, recording: 5 }, { name: 'REC02', up: true, ok: 10, total: 10, recording: 7 }],
  problems: [{ id: 'cam-1', name: 'Loading dock', issue: 'Not responding', recorder: 'REC01' }], unchecked: [],
  alarms: [{ label: 'High', value: 2 }, { label: 'Low', value: 5 }], ...over,
});

function dashboard(hours, over = {}) {
  const n = 12, step = hours * 3600 / n;
  return {
    enabled: true, connected: true, running: false, error: '', age: 240, server: 'Lab', data: statusCheck(),
    first_seen: { 'camera|cam-1': NOW - 3 * 3600 },
    history: { hours, step, now: NOW, first: NOW - 40 * 86400,
      points: Array.from({ length: n }, (_, i) => ({ t: NOW - (n - 1 - i) * step, ok: i === 4 ? null : 18 + i % 3, total: 20, disk: i === 4 ? null : 80 + i, alarms: i === 4 ? null : i })) },
    yesterday: { ok: 20, total: 20, disk: 91, alarms: 7 },
    retention: { enabled: true, running: false, error: '', last: { ts: NOW - 7200, items: [{ label: 'On target', value: 17 }, { label: 'Short of target', value: 3 }] } },
    ...over,
  };
}

const CONNECTED = { connected: true, profile: 'lab', server: 'http://lab', auth: 'windows', name: 'Lab', include_child_sites: false, recent: [] };
const DISCONNECTED = { connected: false, profile: null, server: null, auth: null, name: null, include_child_sites: false, recent: [] };

/** The built-in AI model on this PC (ModelStore.Status). */
const model = (over = {}) => ({ installed: true, up_to_date: true, name: 'test model', url: 'http://127.0.0.1:9/model.zip', size: 1.4e9,
  state: 'idle', done: 0, total: 0, error: '', ...over });

/** Is there a newer version of the app (AppUpdate.Status). */
const update = (over = {}) => ({ current: '0.0.0', available: false, latest: '0.0.0', notes: '', page: '', size: 0, can_install: true, checked: NOW,
  state: 'idle', done: 0, error: '', ...over });

/** The settings window (SettingsEditor.Read), with one of each kind. */
const settings = (values = {}, over = {}) => {
  const item = (key, section, label, kind, value, more = {}) => ({ key, section, label, kind, help: '', when: '', value: values[key] ?? value, default: value, fixed: false, ...more });
  const saved = k => ({ saved: !!(values.saved || []).includes(k), unreadable: false });
  return { file: 'C:\\settings', restart: false, ...over, items: [
    item('AI_PROVIDER', 'AI', 'Which AI to use', 'choice', 'local', { choices: [{ value: 'local', label: 'Built-in model', help: 'Free.' }, { value: 'anthropic', label: 'Claude', help: 'Needs a key.' }, { value: 'openai', label: 'OpenAI or compatible', help: 'Or your own server.' }] }),
    item('LOCAL_DEVICE', 'AI', 'Run it on', 'choice', 'auto', { when: 'AI_PROVIDER=local', choices: [{ value: 'auto', label: 'Graphics card when possible', help: '' }, { value: 'cpu', label: 'Processor only', help: '' }] }),
    item('ANTHROPIC_API_KEY', 'AI', 'API key', 'secret', '', { when: 'AI_PROVIDER=anthropic', ...saved('ANTHROPIC_API_KEY') }),
    item('ANTHROPIC_MODEL', 'AI', 'Model', 'text', 'model-1', { when: 'AI_PROVIDER=anthropic' }),
    item('PHONE_ACCESS', 'Phones', 'Let phones open the page', 'switch', '0'),
    item('PHONE_CERTIFICATE', 'Phones', 'Certificate', 'file', '', { when: 'PHONE_ACCESS=1' }),
    item('GLANCE_MINUTES', 'Dashboard', 'Check XProtect every', 'number', '5', { unit: 'minutes', min: 0, max: 1440 }),
    item('HISTORY_DAYS', 'Dashboard', 'Keep history for', 'number', '90', { unit: 'days', min: 1, max: 730, fixed: true }),
    item('PORT', 'General', 'Port of this page', 'number', '8000', { unit: '', min: 1, max: 65535 }),
  ] };
};

const defaults = () => ({
  'GET /api/settings': settings(),
  'GET /api/status': { version: '0.0.0', provider: 'local', model: 'test model', api_key_set: true, powershell: 'powershell.exe', commands: 500, docs: 400, model_status: 'ready' },
  'GET /api/phones': { on: false, error: '', https: false, signed_in: 0, addresses: [] },
  'GET /api/model': model(),
  'GET /api/update': update(),
  'GET /api/connection': CONNECTED,
  'GET /api/reports': reports,
  'GET /api/glance': { enabled: true, connected: true, running: false, error: '', age: 30, data: statusCheck() },
  'POST /api/glance/refresh': { started: true },
  'GET /api/dashboard': req => dashboard(Number(req.query.hours)),
  'POST /api/dashboard/retention': { started: true },
  'GET /api/undo': { now: NOW, pending: [], recent: [] },
  'GET /api/schedules': { schedules: [], default_folder: 'C:\\Reports', start_with_windows: false },
  'GET /api/email': { provider: 'brevo', configured: false, key_set: false, sender: '', sender_name: '' },
  'GET /api/options/camera': { options: [{ value: 'cam-1', label: 'Loading dock' }, { value: 'cam-2', label: 'Front gate' }] },
  'GET /api/options/recorder': { options: [{ value: 'rec-1', label: 'REC01' }] },
});

/** An error answer, in the app's own form. */
const fail = (status, detail) => ({ __status: status, detail });

const test = base.test.extend({
  /** The pretend app. auto: every test also fails on a script error, a missing file or a call nobody expected. */
  api: [async ({ page, context }, use) => {
    const api = { answers: defaults(), calls: [] }, wrong = [];
    api.sent = key => api.calls.filter(c => c.key === key).map(c => c.body);
    await context.route(u => u.pathname.startsWith('/api/'), async route => {
      const req = route.request(), url = new URL(req.url()), key = `${req.method()} ${url.pathname}`;
      const call = { key, query: Object.fromEntries(url.searchParams), body: req.postData() ? req.postDataJSON() : null };
      api.calls.push(call);
      if (!(key in api.answers)) { wrong.push(`The page called ${key}, which this test does not expect`); await route.fulfill({ status: 404, json: { detail: 'Not found.' } }); return; }
      let a = api.answers[key];
      if (typeof a === 'function') a = await a(call);
      const { __status: status = 200, ...json } = a;
      await route.fulfill({ status, json }).catch(() => { });   // the test may have ended while the page was still asking
    });
    page.on('pageerror', e => wrong.push(`Script error: ${e.message}`));
    page.on('response', r => { if (r.status() >= 400 && !new URL(r.url()).pathname.startsWith('/api/')) wrong.push(`${r.status()} for ${r.url()}`); });
    await use(api);
    base.expect(wrong).toEqual([]);
  }, { auto: true }],
});

module.exports = { test, expect: base.expect, NOW, CONNECTED, DISCONNECTED, result, statusCheck, model, update, settings, dashboard, fail, reports };

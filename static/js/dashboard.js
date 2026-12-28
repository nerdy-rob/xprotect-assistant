// ---- dashboard (drawn from the status checks the server keeps; opens directly at #dashboard)
const dashEl = document.getElementById('dash');
let dashOn = false, dashHours = 168, dashNumbers = false, dashShown = '', dashTimer = null;
const DISK_WARN = 75, DISK_BAD = 90;
const RETENTION_WARN = ['Short of target', 'Nothing in 24 hours', 'No recordings'];

function showView(dash) {
  dashOn = dash;
  document.getElementById('dashMain').hidden = !dash;
  scroller.hidden = document.getElementById('foot').hidden = dash;
  document.getElementById('tabChat').toggleAttribute('aria-current', false);
  document.getElementById('tabDash').toggleAttribute('aria-current', false);
  document.getElementById(dash ? 'tabDash' : 'tabChat').setAttribute('aria-current', 'page');
  dashShown = '';
  loadGlance(); loadDash();
}
function goTo(dash) { if (dash !== dashOn) location.hash = dash ? 'dashboard' : ''; }   // hashchange does the rest, so Back works
document.getElementById('tabChat').onclick = () => goTo(false);
document.getElementById('tabDash').onclick = () => goTo(true);
addEventListener('hashchange', () => showView(location.hash === '#dashboard'));

function dashReport(id) {   // runs in the chat with its default choices
  const r = reportById(id);
  if (r) { goTo(false); runReport(r, {}, []); }
}
function dashLink(text, onclick) { const b = el('button', 'd-link', text); b.type = 'button'; b.onclick = onclick; return b; }
function agoText(seconds) {
  const m = Math.round(seconds / 60);
  if (m < 2) return 'just now';
  if (m < 90) return `${m} minutes ago`;
  const h = Math.round(m / 60);
  return h < 48 ? `${h} hours ago` : `${Math.round(h / 24)} days ago`;
}
function whenText(ts) { return new Date(ts * 1000).toLocaleString([], { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }); }
function level(kind, text) {   // a mark and words, never colour alone
  return el('span', kind ? 'd-' + kind : null, (kind === 'bad' ? '● ' : kind === 'warn' ? '▲ ' : '') + text);
}
const diskKind = pct => pct >= DISK_BAD ? 'bad' : pct >= DISK_WARN ? 'warn' : '';

async function loadDash() {
  clearTimeout(dashTimer);
  if (!dashOn) return;
  let d;
  try {
    const res = await fetch('/api/dashboard?hours=' + dashHours);
    d = await res.json();
    if (!res.ok) throw new Error(d.detail);
  } catch { if (!dashShown) dashEl.replaceChildren(el('p', null, 'Cannot reach the server.')); return; }
  if (!dashOn) return;
  // While a check runs, look again soon
  if (d.running || (d.retention && d.retention.running) || (d.enabled && d.connected && !d.data)) dashTimer = setTimeout(loadDash, 5000);
  const age = d.age === null ? '' : 'Updated ' + agoText(d.age);
  const key = JSON.stringify([d.connected, d.enabled, d.error, d.running, d.data, d.retention, d.first_seen, dashHours, dashNumbers,
                              d.history && d.history.points.map(p => [p.ok, p.disk])]);
  if (key === dashShown) { const a = document.getElementById('dashAge'); if (a) a.textContent = age; return; }
  if (dashEl.querySelector('.d-tip')) { dashTimer = setTimeout(loadDash, 3000); return; }   // someone is reading a chart
  dashShown = key;
  drawDash(d, age);
}

function drawDash(d, age) {
  dashEl.textContent = '';
  if (!d.connected) {
    dashEl.append(el('h2', null, 'Not connected'), el('p', null, 'Connect to an XProtect server to see its dashboard.'), dashLink('Connect', openConn));
    return;
  }
  if (!d.enabled) {
    dashEl.append(el('h2', null, 'The dashboard is switched off'), el('p', null, 'It uses the status checks. Set GLANCE_MINUTES to 5 in the settings and restart the app.'));
    return;
  }
  const now = el('section'), head = el('div', 'd-head'), ageEl = el('span', null, age);
  ageEl.id = 'dashAge';
  const refresh = dashLink(d.running ? 'Checking…' : 'Refresh', async () => {
    refresh.disabled = true; refresh.textContent = 'Checking…';
    try { await fetch('/api/glance/refresh', { method: 'POST' }); } catch { }
    setTimeout(loadDash, 1500);
  });
  refresh.disabled = d.running;
  head.append(el('h2', null, 'Right now'), ageEl, refresh);
  now.append(head);
  if (d.error) now.append(level('bad', 'The last check did not work: ' + d.error));
  dashEl.append(now);
  const g = d.data;
  if (g) { now.append(dashTiles(g)); dashEl.append(dashAttention(d, g)); }
  else if (!d.error) now.append(el('p', null, 'Checking the system. The first figures take up to a minute.'));
  dashEl.append(dashHistory(d.history));
  dashEl.append(dashPanels(d, g));
}

function dashTiles(g) {
  const row = el('div', 'd-row');
  const tile = (label, value, of, note, report) => {
    const t = el('button', 'd-tile'), v = el('b', null, value);
    t.type = 'button'; t.title = 'Open the report'; t.onclick = () => dashReport(report);
    if (of) v.append(el('small', null, ' ' + of));
    t.append(el('span', null, label), v, note);
    row.append(t);
  };
  const total = Math.max(g.cameras, g.cameras_enabled || 0), bad = total - g.cameras_ok, down = g.recorders - g.recorders_up;
  tile('Cameras OK', g.cameras_ok, `of ${total}`, bad > 0 ? level('bad', `${bad} not OK`) : level('', 'No problems'), 'health');
  tile('Recording now', g.recording, '', g.recording_off ? level('warn', `${g.recording_off} with recording switched off`) : level('', 'Varies with motion'), 'recording');
  tile('Recording servers up', g.recorders_up, `of ${g.recorders}`, down > 0 ? level('bad', `${down} not answering`) : level('', 'All answering'), 'recorders');
  if (g.disk_pct !== null) tile('Fullest disk', `${g.disk_pct}%`, '', level(diskKind(g.disk_pct), g.disk_name), 'storage');
  else tile('Fullest disk', '–', '', level('', 'Disks could not be read (WinRM)'), 'storage');
  if (g.alarms) {
    const high = g.alarms.filter(a => a.label === 'High').reduce((n, a) => n + a.value, 0);
    tile('Open alarms', g.alarms.reduce((n, a) => n + a.value, 0), '', high ? level('bad', `${high} high priority`) : level('', 'None high priority'), 'open_alarms');
  } else tile('Open alarms', '–', '', level('', 'Alarms could not be read'), 'open_alarms');
  return row;
}

function dashAttention(d, g) {
  const sec = el('section'), rows = [], seen = d.first_seen || {}, nowTs = d.history.now;
  const since = key => seen[key] ? agoText(nowTs - seen[key]) : 'just now';
  (g.unchecked || []).forEach(r => rows.push(['bad', r, 'Recording server not reachable', r, since('recorder|' + r), 'recorders', 'Recording servers']));
  (g.problems || []).forEach(p => rows.push(['bad', p.name, p.issue, p.recorder, since('camera|' + p.id), 'health', 'Camera health']));
  (g.disks || []).filter(x => x.pct >= DISK_WARN).forEach(x =>
    rows.push([diskKind(x.pct), `Disk ${x.name}`, `${x.pct}% full`, x.recorder, since(`disk|${x.recorder}|${x.name}`), 'storage', 'Disk usage']));
  const last = d.retention && d.retention.last;
  if (last) last.items.filter(i => RETENTION_WARN.includes(i.label)).forEach(i =>
    rows.push(['warn', `${i.value} camera${i.value === 1 ? '' : 's'}`, 'Retention: ' + i.label.toLowerCase(), '', 'Checked ' + agoText(nowTs - last.ts), 'retention', 'Retention check']));
  sec.append(el('h2', null, 'Needs attention'));
  if (!rows.length) { sec.append(el('p', null, 'Nothing right now.')); return sec; }
  const box = el('div', 'd-scroll'), t = el('table', 'd-table d-attention'), hr = el('tr'), body = el('tbody');
  [['What', '28%'], ['Problem', '24%'], ['Recording server', '16%'], ['First seen', '16%'], ['Report', '16%']].forEach(([h, w]) => {
    const th = el('th', null, h); th.scope = 'col'; th.style.width = w; hr.append(th); });
  const thead = el('thead'); thead.append(hr); t.append(thead, body);
  rows.forEach(([kind, what, problem, where, when, report, label]) => {
    const tr = el('tr'), th = el('th'), last = el('td');
    th.scope = 'row';
    th.append(el('span', 'd-' + kind, kind === 'bad' ? '● ' : '▲ '), document.createTextNode(what));
    last.append(dashLink(label, () => dashReport(report)));
    tr.append(th, el('td', null, problem), el('td', null, where), el('td', null, when), last);
    body.append(tr);
  });
  box.append(t); sec.append(box);
  const more = g.cameras - g.cameras_ok - (g.problems || []).length;
  if (more > 0) sec.append(el('p', null, `And ${more} more cameras with problems. The camera health check lists them all.`));
  return sec;
}

function dashHistory(h) {
  const sec = el('section'), head = el('div', 'd-head'), ranges = el('div', 'd-ranges');
  [[24, 'Last 24 hours'], [168, 'Last 7 days'], [720, 'Last 30 days']].forEach(([v, label]) => {
    const b = el('button', null, label);
    b.type = 'button'; b.setAttribute('aria-pressed', v === dashHours);
    b.onclick = () => { dashHours = v; loadDash(); };
    ranges.append(b);
  });
  head.append(el('h2', null, 'Over time'), ranges,
    dashLink(dashNumbers ? 'Hide the numbers' : 'Show the numbers', () => { dashNumbers = !dashNumbers; loadDash(); }));
  sec.append(head);
  const pts = h.points, from = h.now - h.points.length * h.step;
  if (!h.first || h.first > from) sec.append(el('p', null, h.first
    ? `History starts ${whenText(h.first)}. It grows while XProtect Assistant is running and connected.`
    : 'No history yet. It grows while XProtect Assistant is running and connected.'));
  const most = Math.max(1, ...pts.map(p => p.total || 0)), row = el('div', 'd-row');
  row.append(
    dashChart('Cameras OK', `Lowest count in each period, of ${most} cameras`, h, 'ok', most, p => `${p.ok} of ${p.total}`, v => Math.round(v)),
    dashChart('Fullest recorder disk', 'Highest percentage in each period', h, 'disk', 100, p => `${p.disk}%`, v => v + '%', DISK_BAD));
  sec.append(row);
  if (dashNumbers) {
    const box = el('div', 'd-scroll d-numbers'), t = el('table', 'd-table'), hr = el('tr'), thead = el('thead'), body = el('tbody');
    ['Period ending', 'Cameras OK', 'Fullest disk'].forEach(x => { const th = el('th', null, x); th.scope = 'col'; hr.append(th); });
    thead.append(hr);
    pts.filter(p => p.ok !== null).reverse().forEach(p => {
      const tr = el('tr');
      tr.append(el('td', null, whenText(p.t)), el('td', null, `${p.ok} of ${p.total}`), el('td', null, p.disk === null ? '–' : p.disk + '%'));
      body.append(tr);
    });
    t.append(thead, body); box.append(t); sec.append(box);
  }
  return sec;
}

function dashChart(title, sub, h, key, max, valueText, tickText, limit) {
  const box = el('div', 'd-panel wide'), head = el('div'), plot = el('div', 'd-plot'), pts = h.points, n = pts.length;
  head.append(el('h3', null, title), el('p', null, sub));
  const x = i => n > 1 ? i / (n - 1) * 100 : 50, y = v => 100 - v / max * 100;
  (max > 1 ? [max, max / 2, 0] : [max, 0]).forEach(v => {
    const tick = el('span', 'd-tick', tickText(v)), line = el('span', 'd-grid');
    tick.style.top = line.style.top = y(v) + '%';
    plot.append(tick, line);
  });
  if (limit) { const l = el('span', 'd-limit'); l.style.top = y(limit) + '%'; l.append(el('span', null, `Red from ${limit}%`)); plot.append(l); }
  const ns = 'http://www.w3.org/2000/svg', svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', '0 0 100 100'); svg.setAttribute('preserveAspectRatio', 'none');
  svg.setAttribute('role', 'img'); svg.setAttribute('aria-label', `${title}, line chart. Show the numbers lists the values.`);
  const path = (d, set) => { const p = document.createElementNS(ns, 'path'); p.setAttribute('d', d); for (const k in set) p.setAttribute(k, set[k]); svg.append(p); };
  // One line per unbroken stretch: the app was not running in the gaps
  let run = [];
  const flush = () => {
    if (!run.length) return;
    const line = run.map((i, k) => `${k ? 'L' : 'M'}${x(i).toFixed(2)} ${y(pts[i][key]).toFixed(2)}`).join(' ') + (run.length === 1 ? ' h0.01' : '');
    if (run.length > 1) path(`${line} L${x(run[run.length - 1]).toFixed(2)} 100 L${x(run[0]).toFixed(2)} 100 Z`, { fill: 'var(--read)', 'fill-opacity': '.1' });
    path(line, { fill: 'none', stroke: 'var(--read)', 'stroke-width': run.length === 1 ? 8 : 2, 'stroke-linejoin': 'round', 'stroke-linecap': 'round', 'vector-effect': 'non-scaling-stroke' });
    run = [];
  };
  pts.forEach((p, i) => { if (p[key] === null) flush(); else run.push(i); });
  flush();
  plot.append(svg);
  let marks = [];
  const clear = () => { marks.forEach(m => m.remove()); marks = []; };
  plot.onpointermove = e => {
    const r = plot.getBoundingClientRect(), i = Math.max(0, Math.min(n - 1, Math.round((e.clientX - r.left) / r.width * (n - 1)))), p = pts[i];
    clear();
    const cross = el('span', 'd-cross'), tip = el('span', 'd-tip');
    cross.style.left = tip.style.left = x(i) + '%';
    tip.style.transform = x(i) > 60 ? 'translateX(calc(-100% - 10px))' : 'translateX(10px)';
    tip.append(el('b', null, p[key] === null ? 'No checks' : valueText(p)), document.createTextNode(' ' + whenText(p.t)));
    marks = [cross, tip];
    if (p[key] !== null) { const dot = el('span', 'd-dot'); dot.style.left = x(i) + '%'; dot.style.top = y(p[key]) + '%'; marks.push(dot); }
    plot.append(...marks);
  };
  plot.onpointerleave = clear;
  const axis = el('div', 'd-axis');
  axis.append(el('span', null, whenText(pts[0].t)), el('span', null, 'Now'));
  box.append(head, plot, axis);
  return box;
}

function dashPanels(d, g) {
  const sec = el('section'), row = el('div', 'd-row');
  const panel = (title, sub, items, max, link, empty) => {
    const box = el('div', 'd-panel'), head = el('div');
    head.append(el('h3', null, title), el('p', null, sub));
    box.append(head);
    items.forEach(i => {
      const r = el('div', 'd-bar'), track = el('span', 'd-track'), fill = el('span', 'd-fill' + (i.kind ? ' d-' + i.kind : ''));
      fill.style.width = (max > 0 ? Math.min(100, i.value / max * 100) : 0) + '%';
      track.append(fill);
      r.append(el('span', null, i.label), track, el('span', null, (i.kind === 'bad' ? '● ' : i.kind === 'warn' ? '▲ ' : '') + i.value + (i.unit || '')));
      box.append(r);
    });
    if (!items.length) box.append(el('p', null, empty));
    if (link) box.append(link);
    row.append(box);
  };
  const top = list => Math.max(1, ...list.map(i => i.value));
  if (g) {
    const disks = (g.disks || []).slice(0, 8).map(x => ({ label: `${x.recorder} ${x.name}`, value: x.pct, unit: '%', kind: diskKind(x.pct) }));
    const more = (g.disks || []).length - disks.length, unread = (g.disks_unread || []).length;
    panel('Recorder disks', [more > 0 ? `The ${disks.length} fullest` : 'Whole drives, fullest first', unread ? `${unread} server${unread === 1 ? '' : 's'} could not be read` : ''].filter(Boolean).join('. '),
      disks, 100, dashLink('Open disk usage', () => dashReport('storage')), 'No disks could be read. This needs WinRM access to the recording servers.');
    const alarms = g.alarms || [];
    panel('Open alarms by priority', 'The newest 1,000 that are not closed', alarms, top(alarms), dashLink('Open alarms report', () => dashReport('open_alarms')),
      g.alarms ? 'No open alarms.' : 'Alarms could not be read.');
  }
  const r = d.retention;
  if (r && r.enabled) {
    const items = ((r.last && r.last.items) || []).map(i => ({ ...i, kind: RETENTION_WARN.includes(i.label) ? 'warn' : '' }));
    const go = dashLink(r.running ? 'Checking…' : 'Check retention now', async () => {
      go.disabled = true; go.textContent = 'Checking…';
      try { await fetch('/api/dashboard/retention', { method: 'POST' }); } catch { }
      setTimeout(loadDash, 1500);
    });
    go.disabled = r.running;
    panel('Retention against target', r.error ? 'The last check did not work: ' + r.error : r.last ? 'Checked ' + whenText(r.last.ts) : 'Checked in the background',
      items, top(items), go, r.running ? 'The first check is running. It can take a few minutes.' : 'Not checked yet.');
  }
  if (row.childElementCount) sec.append(el('h2', null, 'Storage, alarms and retention'), row);
  return sec;
}

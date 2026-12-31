// ---- dashboard (drawn from the status checks the server keeps; opens directly at #dashboard)
const dashEl = document.getElementById('dash');
let dashOn = false, dashHours = 168, dashNumbers = false, dashShown = '', dashTimer = null, dashAll = false, dashAllServers = false;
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
  const key = JSON.stringify([d.connected, d.enabled, d.error, d.running, d.data, d.retention, d.first_seen, dashHours, dashNumbers, dashAll, dashAllServers, d.yesterday,
                              d.history && d.history.points.map(p => [p.ok, p.disk, p.alarms])]);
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
  const g = d.data, todo = g ? attentionList(d, g) : [];
  head.append(el('h2', null, 'Right now'));
  if (g) head.append(dashSummary(todo, dashGaps(g)));
  head.append(ageEl, refresh);
  now.append(head);
  if (d.error) now.append(level('bad', 'The last check did not work: ' + d.error));
  dashEl.append(now);
  if (g) {
    const row = el('div', 'd-row');
    row.append(dashAttention(todo, g), dashStatus(d, g));
    now.append(dashTiles(d, g), row);
    if ((g.servers || []).length) dashEl.append(dashServers(g));
  }
  else if (!d.error) now.append(el('p', null, 'Checking the system. The first figures take up to a minute.'));
  if (phone) { dashEl.append(el('p', null, 'The history is on the PC. This page shows what your account can see right now.')); return; }
  dashEl.append(dashHistory(d.history));
  dashEl.append(dashPanels(d, g));
}

const DASH_ICONS = {
  camera: 'M3 7h11a1 1 0 0 1 1 1v8a1 1 0 0 1-1 1H3a1 1 0 0 1-1-1V8a1 1 0 0 1 1-1zM15 11l6-3v8l-6-3',
  record: 'M12 4a8 8 0 1 0 0 16a8 8 0 1 0 0-16zM12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z',
  server: 'M4 4h16v7H4zM4 13h16v7H4zM8 7.5h.01M8 16.5h.01',
  disk: 'M12 3c4.4 0 8 1.3 8 3s-3.6 3-8 3s-8-1.3-8-3s3.6-3 8-3zM4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3',
  alarm: 'M6 16V10a6 6 0 0 1 12 0v6l2 2H4zM10 21h4',
};
function dashSvg(size, cls) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', `0 0 ${size} ${size}`); svg.setAttribute('class', cls); svg.setAttribute('aria-hidden', 'true');
  return svg;
}
function dashShape(svg, tag, set) {
  const s = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const k in set) s.setAttribute(k, set[k]);
  svg.append(s);
}
const cameraTotal = g => Math.max(g.cameras, g.cameras_enabled || 0);
const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;
const pill = (kind, text) => el('span', 'd-pill ' + kind, (kind === 'bad' ? '● ' : kind === 'warn' ? '▲ ' : '✓ ') + text);

/** What this check could not read, so that nothing found is not taken for nothing wrong. */
function dashGaps(g) {
  const why = Object.fromEntries((g.disk_errors || []).map(x => [x.recorder, x.why])), gaps = [];
  (g.disks_unread || []).forEach(r => gaps.push(`the disks of ${r}` + (why[r] ? ` (${why[r]})` : '')));
  if (!g.alarms) gaps.push('open alarms');
  return gaps;
}

function dashSummary(todo, gaps) {
  const bad = todo.filter(t => t.kind === 'bad').length, warn = todo.length - bad;
  if (!todo.length) return gaps.length ? el('span', 'd-pill', 'No problems found, not everything checked') : pill('good', 'All good');
  const s = el('span', 'd-summary');
  if (bad) s.append(pill('bad', plural(bad, 'problem')));
  if (warn) s.append(pill('warn', plural(warn, 'warning')));
  return s;
}

function dashTiles(d, g) {
  const row = el('div', 'd-row'), y = d.yesterday || {};
  // Change since the check 24 hours ago, once the history reaches that far
  const change = (now, before, unit) => {
    if (before === null || before === undefined || now === null) return '';
    const n = now - before;
    return n ? `${n > 0 ? '+' : '−'}${Math.abs(n)}${unit || ''} since yesterday` : 'Same as yesterday';
  };
  const tile = (icon, label, value, of, note, report, kind, delta) => {
    const t = el('button', 'd-tile' + (kind ? ' ' + kind : '')), v = el('b', null, value), svg = dashSvg(24, 'd-icon');
    dashShape(svg, 'path', { d: DASH_ICONS[icon] });
    t.type = 'button'; t.title = 'Open the report'; t.onclick = () => dashReport(report);
    if (of) v.append(el('small', null, ' ' + of));
    t.append(svg, el('span', null, label), v, note);
    if (delta) t.append(el('span', 'd-delta', delta));
    row.append(t);
  };
  const total = cameraTotal(g), bad = total - g.cameras_ok, down = g.recorders - g.recorders_up;
  tile('camera', 'Cameras OK', g.cameras_ok, `of ${total}`, bad > 0 ? level('bad', `${bad} not OK`) : level('', 'No problems'), 'health', bad > 0 ? 'bad' : 'good', change(g.cameras_ok, y.ok));
  tile('record', 'Recording now', g.recording, '', g.recording_off ? level('warn', `${g.recording_off} with recording switched off`) : level('', 'Varies with motion'), 'recording', g.recording_off ? 'warn' : '');
  tile('server', 'Recording servers up', g.recorders_up, `of ${g.recorders}`, down > 0 ? level('bad', `${down} not answering`) : level('', 'All answering'), 'recorders', down > 0 ? 'bad' : 'good');
  if (g.disk_pct !== null) tile('disk', 'Fullest disk', `${g.disk_pct}%`, '', level(diskKind(g.disk_pct), g.disk_name), 'storage', diskKind(g.disk_pct) || 'good', change(g.disk_pct, y.disk, '%'));
  else {
    const s = (g.storages || []).filter(x => x.pct !== null).sort((a, b) => b.pct - a.pct)[0];
    if (s) tile('disk', 'Fullest storage', `${s.pct}%`, 'of its limit', level('', `${sizeText(s.used_gb)} of ${sizeText(s.size_gb)}, ${s.name}`), 'storage');
    else tile('disk', 'Fullest disk', '–', '', level('', 'Disks could not be read'), 'storage');
  }
  if (g.alarms) {
    const high = highAlarms(g), all = g.alarms.reduce((n, a) => n + a.value, 0);
    tile('alarm', 'Open alarms', all, '', high ? level('bad', `${high} high priority`) : level('', 'None high priority'), 'open_alarms', high ? 'bad' : '', change(all, y.alarms));
  } else tile('alarm', 'Open alarms', '–', '', level('', 'Alarms could not be read'), 'open_alarms');
  return row;
}

/** 3588.2 GB as '3.5 TB'. */
const sizeText = gb => gb >= 1024 ? `${(gb / 1024).toFixed(1)} TB` : `${Math.round(gb)} GB`;
const highAlarms = g => (g.alarms || []).filter(a => a.label === 'High').reduce((n, a) => n + a.value, 0);

/** What needs attention, problems before warnings: { kind, what, detail, when, report }. */
function attentionList(d, g) {
  const list = [], seen = d.first_seen || {}, nowTs = d.history.now;
  const since = key => seen[key] ? agoText(nowTs - seen[key]) : 'just now';
  const add = (kind, what, detail, when, report) => list.push({ kind, what, detail, when, report });
  (g.unchecked || []).forEach(r => add('bad', r, 'Recording server not reachable', since('recorder|' + r), 'recorders'));
  (g.problems || []).forEach(p => add('bad', p.name, `${p.issue} · ${p.recorder}`, since('camera|' + p.id), 'health'));
  (g.storages || []).filter(x => !x.available).forEach(x => add('bad', `Storage ${x.name} on ${x.recorder}`, 'Not available to XProtect', '', 'storage'));
  if (highAlarms(g)) add('bad', plural(highAlarms(g), 'open alarm'), 'High priority', '', 'open_alarms');
  (g.disks || []).filter(x => x.pct >= DISK_WARN).forEach(x =>
    add(diskKind(x.pct), `Disk ${x.name} on ${x.recorder}`, `${x.pct}% full`, since(`disk|${x.recorder}|${x.name}`), 'storage'));
  const last = d.retention && d.retention.last;
  if (last) last.items.filter(i => RETENTION_WARN.includes(i.label)).forEach(i =>
    add('warn', plural(i.value, 'camera'), 'Retention: ' + i.label.toLowerCase(), 'checked ' + agoText(nowTs - last.ts), 'retention'));
  return [...list.filter(i => i.kind === 'bad'), ...list.filter(i => i.kind !== 'bad')];
}

const ATTENTION_FIRST = 6;
function dashAttention(todo, g) {
  const box = el('div', 'd-panel wide d-attention'), ul = el('ul', 'd-list');
  box.append(el('h3', null, 'Needs attention'));
  const gaps = dashGaps(g), unread = gaps.length ? el('p', 'd-gaps', `Not checked: ${gaps.slice(0, 3).join('; ')}${gaps.length > 3 ? `; and ${gaps.length - 3} more` : ''}.`) : '';
  if (!todo.length) { box.append(el('p', null, gaps.length ? 'Nothing found.' : 'Nothing right now.'), unread); return box; }
  (dashAll ? todo : todo.slice(0, ATTENTION_FIRST)).forEach(i => {
    const li = el('li'), b = el('button'), text = el('span', 'd-what');
    b.type = 'button'; b.title = 'Open the report'; b.onclick = () => dashReport(i.report);
    text.append(el('b', null, i.what), el('small', null, i.detail));
    b.append(text, pill(i.kind, i.kind === 'bad' ? 'Problem' : 'Warning'), el('span', 'd-when', i.when));
    li.append(b); ul.append(li);
  });
  box.append(ul);
  const more = g.cameras - g.cameras_ok - (g.problems || []).length;
  if (more > 0 && (dashAll || todo.length <= ATTENTION_FIRST)) box.append(el('p', null, `And ${plural(more, 'more camera')} with problems. The camera health check lists them all.`));
  if (todo.length > ATTENTION_FIRST) box.append(dashLink(dashAll ? 'Show fewer' : `Show all ${todo.length}`, () => { dashAll = !dashAll; loadDash(); }));
  box.append(unread);
  return box;
}

/** A ring and a legend: the cameras that are OK, have a problem, or could not be checked. */
function dashStatus(d, g) {
  const box = el('div', 'd-panel d-status'), total = cameraTotal(g);
  const parts = [['good', 'OK', g.cameras_ok], ['bad', 'With a problem', g.cameras - g.cameras_ok], ['none', 'Server not answering', total - g.cameras]].filter(p => p[2] > 0);
  box.append(el('h3', null, 'Camera status'));
  const ring = el('div', 'd-ring'), svg = dashSvg(120, ''), len = 2 * Math.PI * 52, gap = parts.length > 1 ? 3 : 0;
  let at = 0;
  parts.forEach(([kind, , n]) => {
    const part = n / total * len;
    dashShape(svg, 'circle', { class: 'd-arc ' + kind, cx: 60, cy: 60, r: 52, 'stroke-dasharray': `${Math.max(1, part - gap)} ${len}`, 'stroke-dashoffset': -at });
    at += part;
  });
  // Rounded down, so 100% always means every camera
  ring.append(svg, el('b', null, total ? `${Math.floor(g.cameras_ok / total * 100)}%` : '–'), el('span', null, 'OK'));
  const legend = el('ul', 'd-legend');
  parts.forEach(([kind, label, n]) => { const li = el('li'); li.append(el('i', kind), el('span', null, label), el('b', null, n)); legend.append(li); });
  box.append(ring, legend);
  const last = d.retention && d.retention.last;
  if (last) {
    const all = last.items.reduce((n, i) => n + i.value, 0), short = last.items.filter(i => RETENTION_WARN.includes(i.label)).reduce((n, i) => n + i.value, 0);
    if (all) box.append(dashMeter('Keeping recordings long enough', `${all - short} of ${all}`, (all - short) / all * 100, short ? 'warn' : 'good'));
  }
  return box;
}
function dashMeter(label, value, pct, kind) {
  const m = el('div', 'd-meter'), head = el('div'), track = el('span', 'd-track'), fill = el('span', 'd-fill ' + (kind ? 'd-' + kind : ''));
  fill.style.width = Math.max(0, Math.min(100, pct)) + '%';
  head.append(el('span', null, label), el('b', null, (kind === 'bad' ? '● ' : kind === 'warn' ? '▲ ' : '') + value));
  track.append(fill); m.append(head, track);
  return m;
}

const SERVERS_FIRST = 8;
function dashServers(g) {
  const sec = el('section'), grid = el('div', 'd-servers'), all = g.servers, unread = new Set(g.disks_unread || []), lost = new Set((g.storages || []).filter(x => !x.available).map(x => x.recorder));
  const kindOf = s => {
    const fullest = Math.max(0, ...(g.disks || []).filter(x => x.recorder === s.name).map(x => x.pct));
    return !s.up || s.ok < s.total || lost.has(s.name) ? 'bad' : diskKind(fullest) || 'good';
  };
  const rank = { bad: 0, warn: 1, good: 2 };
  const list = all.map(s => ({ ...s, kind: kindOf(s) })).sort((a, b) => rank[a.kind] - rank[b.kind]);
  sec.append(el('h2', null, 'Recording servers'));
  (dashAllServers ? list : list.slice(0, SERVERS_FIRST)).forEach(s => {
    const c = el('div', 'd-panel d-server'), head = el('div', 'd-server-head'), disks = (g.disks || []).filter(x => x.recorder === s.name);
    head.append(el('h3', null, s.name), pill(s.kind, !s.up ? 'Not answering' : s.kind === 'bad' ? 'Problem' : s.kind === 'warn' ? 'Warning' : 'OK'));
    c.append(head);
    if (s.up) c.append(dashMeter('Cameras OK', `${s.ok} of ${s.total}`, s.total ? s.ok / s.total * 100 : 0, s.ok < s.total ? 'bad' : 'good'));
    else c.append(el('p', null, 'Its cameras could not be checked.'));
    disks.slice(0, 3).forEach(x => c.append(dashMeter('Disk ' + x.name, x.pct + '%', x.pct, diskKind(x.pct))));
    if (unread.has(s.name)) {
      const stores = (g.storages || []).filter(x => x.recorder === s.name && x.pct !== null).slice(0, 3);
      stores.forEach(x => c.append(dashMeter('Storage ' + x.name, `${sizeText(x.used_gb)} of ${sizeText(x.size_gb)}`, x.pct, '')));
      c.append(el('p', null, stores.length ? 'Disks could not be read. A storage near its limit is normal: XProtect then deletes or archives the oldest recordings.' : 'Disks could not be read.'));
    }
    if (s.up) c.append(el('p', null, `${s.recording} recording now`));
    grid.append(c);
  });
  sec.append(grid);
  if (list.length > SERVERS_FIRST) sec.append(dashLink(dashAllServers ? 'Show fewer' : `Show all ${list.length}`, () => { dashAllServers = !dashAllServers; loadDash(); }));
  if (g.recorders > all.length) sec.append(el('p', null, `The first ${all.length} of ${g.recorders}, those with problems first.`));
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
  const mostAlarms = 2 * Math.ceil(Math.max(2, ...pts.map(p => p.alarms || 0)) / 2);   // even, so the middle line is a whole number
  row.append(
    dashChart('Cameras OK', `Lowest count in each period, of ${most} cameras`, h, 'ok', most, p => `${p.ok} of ${p.total}`, v => Math.round(v)),
    pts.some(p => p.disk !== null) ? dashChart('Fullest recorder disk', 'Highest percentage in each period', h, 'disk', 100, p => `${p.disk}%`, v => v + '%', DISK_BAD) : '',
    dashChart('Open alarms', 'Highest count in each period', h, 'alarms', mostAlarms, p => plural(p.alarms, 'open alarm'), v => Math.round(v)));
  sec.append(row);
  if (dashNumbers) {
    const box = el('div', 'd-scroll d-numbers'), t = el('table', 'd-table'), hr = el('tr'), thead = el('thead'), body = el('tbody');
    ['Period ending', 'Cameras OK', 'Fullest disk', 'Open alarms'].forEach(x => { const th = el('th', null, x); th.scope = 'col'; hr.append(th); });
    thead.append(hr);
    pts.filter(p => p.ok !== null).reverse().forEach(p => {
      const tr = el('tr');
      tr.append(el('td', null, whenText(p.t)), el('td', null, `${p.ok} of ${p.total}`), el('td', null, p.disk === null ? '–' : p.disk + '%'), el('td', null, p.alarms ?? '–'));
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
  pts.forEach((p, i) => { if ((p[key] ?? null) === null) flush(); else run.push(i); });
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
    tip.append(el('b', null, (p[key] ?? null) === null ? (p.ok === null ? 'No checks' : 'Not read') : valueText(p)), document.createTextNode(' ' + whenText(p.t)));
    marks = [cross, tip];
    if ((p[key] ?? null) !== null) { const dot = el('span', 'd-dot'); dot.style.left = x(i) + '%'; dot.style.top = y(p[key]) + '%'; marks.push(dot); }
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
      r.append(el('span', null, i.label), track, el('span', null, (i.kind === 'bad' ? '● ' : i.kind === 'warn' ? '▲ ' : '') + i.value));
      box.append(r);
    });
    if (!items.length) box.append(el('p', null, empty));
    if (link) box.append(link);
    row.append(box);
  };
  const top = list => Math.max(1, ...list.map(i => i.value));
  if (g) {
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
  if (row.childElementCount) sec.append(el('h2', null, 'Alarms and retention'), row);
  return sec;
}

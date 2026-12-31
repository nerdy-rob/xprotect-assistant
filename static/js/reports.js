// Quick reports: fixed read-only scripts that run without the AI model
let REPORT_LIST = [], REPORT_GROUPS = [];
async function loadReports() {
  try {
    const d = await api('GET', '/api/reports');
    REPORT_LIST = d.reports || []; REPORT_GROUPS = d.groups || [];
  } catch { return; }
  const bar = document.getElementById('quick');
  bar.querySelectorAll('button').forEach(b => b.remove());
  REPORT_LIST.filter(r => r.pinned).forEach(rep => {
    const b = el('button', null, rep.label);
    b.type = 'button';
    b.title = rep.explanation + (rep.params.length ? '' : ' (runs without the AI model)');
    b.onclick = () => rep.direct ? runDirect(rep) : startReport(rep);
    bar.append(b);
  });
  const sched = el('button', 'more', 'Scheduled reports…');
  sched.type = 'button';
  sched.title = 'Run a report automatically and save it to a folder';
  sched.onclick = openSchedules;
  if (!phone) bar.append(sched);
  const more = el('button', 'more', phone ? 'All reports…' : 'All reports and actions…');
  more.type = 'button';
  more.onclick = openReports;
  bar.append(more);
  bar.hidden = !REPORT_LIST.length;
  renderReportGroups();
}

const repDlg = document.getElementById('repDlg');
const repForm = document.getElementById('repForm');
const repList = document.getElementById('repList');
document.getElementById('repClose').onclick = () => repDlg.close();
document.getElementById('repBack').onclick = () => { repForm.hidden = true; repList.hidden = false; };

function renderReportGroups() {
  const box = document.getElementById('repGroups');
  box.textContent = '';
  renderSaved(box);
  REPORT_GROUPS.forEach(g => {
    const items = REPORT_LIST.filter(r => r.group === g);
    if (!items.length) return;
    const sec = el('section', 'rep-group');
    sec.append(el('h3', null, g));
    const grid = el('div', 'rep-grid');
    items.forEach(rep => {
      const b = el('button', 'rep-item');
      b.type = 'button';
      b.append(document.createTextNode(rep.label));
      if (rep.changes) { b.append(document.createTextNode(' ')); b.append(el('span', 'tag-change', 'needs approval')); }
      b.append(el('small', null, rep.explanation));
      b.onclick = () => startReport(rep);
      grid.append(b);
    });
    sec.append(grid);
    box.append(sec);
  });
}

function openReports() {
  if (!connected) { openConn(); return; }
  repForm.hidden = true; repList.hidden = false;
  if (!repDlg.open) repDlg.showModal();
}

// Pinned reports whose inputs are only a filter run at once, unfiltered; the filter is under All reports.
function runDirect(rep) {
  if (!connected) { openConn(); return; }
  if (!busy) runReport(rep, {}, []);
}

// ---- saved reports: a report with its inputs under a name, kept in this browser
const SAVED_MAX = 20;
function savedReports() {
  try {
    const l = JSON.parse(localStorage.getItem('xpa.saved') || '[]');
    return Array.isArray(l) ? l.filter(s => s && typeof s.name === 'string' && reportById(s.report)) : [];
  } catch { return []; }
}
function keepSaved(list) { localStorage.setItem('xpa.saved', JSON.stringify(list)); renderReportGroups(); }

function renderSaved(box) {
  const list = savedReports();
  if (!list.length) return;
  const sec = el('section', 'rep-group');
  sec.append(el('h3', null, 'Saved by you'));
  const grid = el('div', 'rep-grid');
  list.forEach(s => {
    const rep = reportById(s.report), cell = el('div', 'saved-item');
    const b = el('button', 'rep-item');
    b.type = 'button';
    b.append(document.createTextNode(s.name));
    b.append(el('small', null, [rep.label, ...(s.shown || [])].join(' · ')));
    b.onclick = () => { if (busy) return; repDlg.close(); runReport(rep, s.params || {}, s.shown || []); };
    const x = el('button', 'saved-del', '×');
    x.type = 'button'; x.title = `Delete "${s.name}"`; x.setAttribute('aria-label', x.title);
    x.onclick = () => keepSaved(savedReports().filter(y => y.name !== s.name));
    cell.append(b, x);
    grid.append(cell);
  });
  sec.append(grid);
  box.append(sec);
}

// A report with inputs opens its form; one without runs straight away.
function startReport(rep) {
  if (!connected) { openConn(); return; }
  if (busy) return;
  if (!rep.params.length) { if (repDlg.open) repDlg.close(); runReport(rep, {}, []); return; }
  openReportForm(rep);
}

async function openReportForm(rep) {
  repList.hidden = true; repForm.hidden = false;
  if (!repDlg.open) repDlg.showModal();
  document.getElementById('repFormTitle').textContent = rep.label;
  document.getElementById('repFormHint').textContent = rep.explanation;
  document.getElementById('repChanges').hidden = !rep.changes;
  const err = document.getElementById('repError'); err.hidden = true;
  const go = document.getElementById('repGo');
  go.textContent = rep.changes ? 'Prepare' : 'Run';
  const fields = document.getElementById('repFields');
  const inputs = buildFields(rep.params, fields, err);
  repForm.onsubmit = ev => {
    ev.preventDefault();
    const got = collectFields(inputs, err);
    if (!got) return;
    repDlg.close();
    runReport(rep, got.params, got.shown);
  };
  // Actions that change XProtect are not saved: each one is filled in and checked anew.
  const saveBox = document.getElementById('repSave'), saveName = document.getElementById('repSaveName');
  saveBox.hidden = rep.changes; saveName.value = '';
  document.getElementById('repSaveBtn').onclick = () => {
    const fail = t => { err.textContent = t; err.hidden = false; };
    err.hidden = true;
    const name = saveName.value.trim();
    if (!name) { fail('Give it a name to save it under.'); saveName.focus(); return; }
    const got = collectFields(inputs, err);
    if (!got) return;
    const others = savedReports().filter(s => s.name.toLowerCase() !== name.toLowerCase());
    if (others.length >= SAVED_MAX) { fail(`You can save up to ${SAVED_MAX}. Delete one first.`); return; }
    try { keepSaved([...others, { name, report: rep.id, params: got.params, shown: got.shown }]); }
    catch { fail('This browser does not allow saving.'); return; }
    repForm.hidden = true; repList.hidden = false;
  };
  setTimeout(() => (inputs[0] && inputs[0][1]).focus(), 50);
}

// Builds the inputs for a report's params into box; returns [[param, control], ...]. values pre-fills them.
function buildFields(params, box, err, values) {
  box.textContent = '';
  const inputs = [];
  values = values || {};
  for (const p of params) {
    const lab = el('label', 'field', p.label + (p.required || p.type === 'choice' ? '' : ' (optional)'));
    let ctl;
    if (p.type === 'choice') {
      ctl = document.createElement('select');
      const want = values[p.name] ?? p.default;
      p.choices.forEach(([v, t]) => { const o = el('option', null, t); o.value = v; if (v === want) o.selected = true; ctl.append(o); });
    } else if (p.type === 'datetime') {
      ctl = document.createElement('input'); ctl.type = 'datetime-local';
      const d = new Date(Date.now() + (p.default_hours || 0) * 3600000), z = n => String(n).padStart(2, '0');
      ctl.value = values[p.name] || `${d.getFullYear()}-${z(d.getMonth() + 1)}-${z(d.getDate())}T${z(d.getHours())}:${z(d.getMinutes())}`;
    } else if (p.type === 'text') {
      ctl = document.createElement('input'); ctl.type = 'text'; ctl.maxLength = p.max || 100;
      ctl.placeholder = p.placeholder || ''; ctl.value = values[p.name] ?? (p.default || ''); ctl.spellcheck = false;
    } else {
      ctl = document.createElement('select');
      const first = el('option', null, 'Loading…'); first.value = ''; ctl.append(first);
      ctl.disabled = true;
      loadOptions(p, ctl, err, values[p.name]);
    }
    ctl.name = p.name;
    if (p.required && p.type !== 'choice') ctl.required = true;
    lab.append(ctl);
    box.append(lab);
    inputs.push([p, ctl]);
  }
  setTimeout(() => (inputs[0] && inputs[0][1]).focus(), 50);
  return inputs;
}

// Reads the inputs back: {params, shown}, or null (with the error shown) when a required one is empty.
function collectFields(inputs, err) {
  const params = {}, shown = [];
  for (const [p, ctl] of inputs) {
    const v = (ctl.value || '').trim();
    if (p.required && !v) { err.textContent = `${p.label} is required.`; err.hidden = false; ctl.focus(); return null; }
    params[p.name] = v;
    if (ctl.tagName === 'SELECT' && ctl.selectedIndex >= 0) {
      const t = ctl.options[ctl.selectedIndex].textContent;
      params[p.name + '__label'] = t;
      if (v || p.type !== 'choice') shown.push(`${p.label}: ${t}`);
    } else if (v) shown.push(`${p.label}: ${p.type === 'datetime' ? v.replace('T', ' ') : v}`);
  }
  return { params, shown };
}

async function loadOptions(p, ctl, err, selected) {
  try {
    const res = await fetch('/api/options/' + p.type);
    const body = await res.json();
    if (!res.ok) throw new Error(body.detail || res.statusText);
    ctl.textContent = '';
    if (!p.required) { const o = el('option', null, p.all_label || '(any)'); o.value = ''; ctl.append(o); }
    else { const o = el('option', null, body.options.length ? 'Choose…' : 'Nothing to choose from'); o.value = ''; ctl.append(o); }
    body.options.forEach(x => { const o = el('option', null, x.label); o.value = x.value; if (x.value === selected) o.selected = true; ctl.append(o); });
    ctl.disabled = false;
  } catch (e) {
    ctl.textContent = ''; const o = el('option', null, 'Could not load the list'); o.value = ''; ctl.append(o);
    err.textContent = String(e.message || e); err.hidden = false;
  }
}

document.getElementById('repToSch').onclick = ev => { ev.preventDefault(); repDlg.close(); openSchedules(); };

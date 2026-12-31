// ---- status strip (refreshed by the server every few minutes)
const glanceEl = document.getElementById('glance');
let glanceTimer = null;
function reportById(id) { return REPORT_LIST.find(r => r.id === id); }
function glanceItem(label, value, cls, reportId, tip) {
  const s = el('span', 'g-item' + (cls ? ' ' + cls : ''));
  s.append(document.createTextNode(label + ' '));
  s.append(el('b', null, value));
  if (tip) s.title = tip;
  if (reportId) s.onclick = () => { const r = reportById(reportId); if (r) startReport(r); };
  return s;
}
async function loadGlance() {
  let g;
  if (dashOn) { glanceEl.hidden = true; return; }   // the dashboard shows the same figures
  try { g = await fetch('/api/glance').then(r => r.json()); } catch { return; }
  if (dashOn) return;
  glanceEl.textContent = '';
  if (!g.enabled || !g.connected) { glanceEl.hidden = true; return; }
  glanceEl.hidden = false;
  const d = g.data;
  if (!d) {
    glanceEl.append(el('span', null, g.running ? 'Checking system status…' : (g.error ? 'Status not available: ' + g.error : 'Status will appear shortly…')));
    return;
  }
  const camCls = d.cameras_ok < d.cameras ? (d.cameras_ok < d.cameras * 0.9 ? 'bad' : 'warn') : '';
  glanceEl.append(glanceItem('Cameras OK', `${d.cameras_ok}/${d.cameras}`, camCls, 'health', 'Cameras started and without errors. Click for the camera health check.'));
  glanceEl.append(glanceItem('Recording', `${d.recording}`, '', 'recording', 'Cameras recording right now (cameras that record on motion only show while there is motion)'));
  glanceEl.append(glanceItem('Recording servers up', `${d.recorders_up}/${d.recorders}`, d.recorders_up < d.recorders ? 'bad' : '', 'recorders', (d.errors || []).join('\n') || 'Click for recording servers and failover'));
  if (d.disk_pct !== null && d.disk_pct !== undefined) {
    glanceEl.append(glanceItem('Fullest disk', `${d.disk_pct}%`, d.disk_pct >= 90 ? 'bad' : d.disk_pct >= 75 ? 'warn' : '', 'storage', `${d.disk_name}. Click for recorder disk usage.`));
  }
  if (d.recording_off) {
    glanceEl.append(glanceItem('Recording switched off', `${d.recording_off}`, 'warn', 'recording', 'Enabled cameras that never record because recording is switched off in their settings. Click for the list.'));
  }
  const age = el('span', 'g-age', g.running ? 'updating…' : (g.age < 90 ? 'updated just now' : `updated ${Math.round(g.age / 60)} min ago`));
  glanceEl.append(age);
  const btn = el('button', null, 'Refresh');
  btn.type = 'button'; btn.title = 'Check again now';
  btn.onclick = async () => { btn.disabled = true; await fetch('/api/glance/refresh', { method: 'POST' }); setTimeout(loadGlance, 1500); };
  glanceEl.append(btn);
}
function startGlance() {
  loadGlance(); loadUndo();
  if (!glanceTimer) glanceTimer = setInterval(() => { loadGlance(); loadUndo(); loadDash(); if (!phone) loadPhones(); }, 30000);
}

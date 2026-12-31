// ---- scheduled undo (enable/disable a camera, switched back after a set time)
const undoBar = document.getElementById('undoBar');
function hhmm(ts) { return new Date(ts * 1000).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }); }
async function loadUndo() {
  if (phone) return;
  let u;
  try { u = await fetch('/api/undo').then(r => r.json()); } catch { return; }
  undoBar.textContent = '';
  const back = st => st === 'Enable' ? 'enabled' : 'disabled';
  (u.pending || []).forEach(e => {
    const row = el('div');
    const mins = Math.max(0, Math.round((e.due - u.now) / 60));
    row.append(el('span', 'u-wait', `Scheduled: '${e.name}' goes back to ${back(e.state)} at ${hhmm(e.due)} (in ${mins} min)`));
    const now = el('button', null, 'Do it now'), cancel = el('button', null, 'Cancel');
    now.type = cancel.type = 'button';
    now.title = `Switch '${e.name}' back to ${back(e.state)} now`;
    cancel.title = `Keep '${e.name}' as it is; nothing will be switched back`;
    now.onclick = async () => { now.disabled = cancel.disabled = true; now.textContent = 'Working…';
      await fetch(`/api/undo/${e.id}/now`, { method: 'POST' }); loadUndo(); };
    cancel.onclick = async () => { now.disabled = cancel.disabled = true;
      await fetch(`/api/undo/${e.id}/cancel`, { method: 'POST' }); loadUndo(); };
    row.append(now, cancel);
    undoBar.append(row);
  });
  (u.recent || []).forEach(d => {
    const row = el('div');
    row.append(el('span', d.ok ? 'u-ok' : 'u-bad',
      d.ok ? `Switched back at ${hhmm(d.ran)}: ${d.message}` : `Could not switch '${d.name}' back at ${hhmm(d.ran)}: ${d.message}`));
    undoBar.append(row);
  });
  undoBar.hidden = !undoBar.childElementCount;
}

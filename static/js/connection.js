// The line at the top right (AI and connection) and the window to connect to XProtect.

async function loadStatus() {
  try {
    const [s, c] = await Promise.all([
      fetch('/api/status').then(r => r.json()),
      fetch('/api/connection').then(r => r.json()),
    ]);
    if (s.phone) return phoneStatus(s, c);
    connInfo = c; connected = c.connected;
    // Test builds are 2.3.0-build.126, releases are 2.3.0
    document.getElementById('version').textContent = 'Version ' + s.version.replace(/-build\.(\d+)$/, ' (build $1)');
    document.getElementById('openSettings').hidden = false;
    statusEl.textContent = '';
    statusEl.append(el('span', 'about-ai', `${s.provider}: ${s.model}  |  ${s.commands} commands known` + (s.docs ? `, ${s.docs} with examples` : '')));
    const line = el('div');
    line.append(document.createTextNode(c.connected ? `Connected to ${c.name || c.server || c.profile}` : 'Not connected'));
    const b = el('button', 'linkbtn', c.connected ? 'Change' : 'Connect');
    b.type = 'button'; b.onclick = openConn;
    line.append(b);
    statusEl.append(line);
    loadPhones();
    if (s.provider === 'local') loadModel();
    else modelBar.hidden = true;   // another AI was chosen in the settings
    if (s.provider !== 'local' && !s.api_key_set) statusEl.append(fixInSettings(`There is no API key for ${s.provider === 'anthropic' ? 'Claude' : 'OpenAI'} yet.`, 'AI'));
    if (!s.powershell) statusEl.append(fixInSettings('PowerShell was not found.', 'Advanced'));
    return c;
  } catch { statusEl.textContent = 'Cannot reach the server.'; return null; }
}

// ---- connection window ----
const dlg = document.getElementById('connDlg');
const connForm = document.getElementById('connForm');
const connError = document.getElementById('connError');
const connGo = document.getElementById('connGo');
const connCancel = document.getElementById('connCancel');
const AUTH_LABEL = { windows: 'Current Windows user', credential: 'Windows or AD account', basic: 'Milestone basic user' };
let connected = false;
let connInfo = null;

dlg.addEventListener('cancel', e => { if (!connected) e.preventDefault(); });
connCancel.onclick = () => dlg.close();
const selectedAuth = () => document.querySelector('input[name=auth]:checked').value;
function syncAuthFields() { document.getElementById('credFields').hidden = selectedAuth() === 'windows'; }
document.querySelectorAll('input[name=auth]').forEach(r => r.addEventListener('change', syncAuthFields));

function setConnBusy(on) {
  connGo.disabled = on;
  connGo.textContent = on ? 'Connecting…' : 'Connect';
  dlg.querySelectorAll('.recent-item').forEach(b => b.disabled = on);
}

function prefill(r) {
  if (!r) return;
  document.getElementById('cServer').value = r.server || '';
  const mode = ['windows', 'credential', 'basic'].includes(r.auth) ? r.auth : 'windows';
  document.querySelector(`input[name=auth][value=${mode}]`).checked = true;
  document.getElementById('cUser').value = r.username || '';
  document.getElementById('cSecure').checked = !!r.secure_only;
  document.getElementById('cChild').checked = !!r.include_child_sites;
  syncAuthFields();
}

function renderRecent(list) {
  const box = document.getElementById('recentList');
  box.textContent = '';
  (list || []).forEach(r => {
    const b = el('button', 'recent-item');
    b.type = 'button';
    b.append(document.createTextNode(r.name || r.server || r.profile));
    b.append(el('small', null, `${AUTH_LABEL[r.auth] || 'Saved profile'}${r.server ? ', ' + r.server : ''}`));
    b.onclick = () => doConnect({ mode: 'profile', profile: r.profile, include_child_sites: !!r.include_child_sites });
    box.append(b);
  });
  document.getElementById('recent').hidden = !(list && list.length);
}

function openConn() {
  if (phone) { openPhoneSignIn(); return; }
  connError.hidden = true;
  connCancel.hidden = !connected;
  if (!dlg.open) dlg.showModal();
  document.getElementById('cServer').focus();
}

async function doConnect(payload) {
  connError.hidden = true;
  setConnBusy(true);
  const previous = connected && connInfo ? connInfo.profile : null;
  try {
    const res = await fetch('/api/connect', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload),
    });
    const body = await res.json();
    if (!res.ok) throw new Error(body.detail || res.statusText);
    connected = true; connInfo = body;
    if (previous && previous !== body.profile) {   // different server: start a fresh conversation
      history.length = 0; chat.textContent = ''; renderEmpty();
    }
    dlg.close();
    await loadStatus();
    renderRecent(body.recent);
    setTimeout(loadGlance, 3000);
    loadDash();
    if (!onTouch) input.focus();
  } catch (e) {
    connError.textContent = String(e.message || e);
    connError.hidden = false;
  } finally {
    document.getElementById('cPass').value = '';
    setConnBusy(false);
  }
}

connForm.addEventListener('submit', e => {
  e.preventDefault();
  const mode = selectedAuth();
  doConnect({
    mode,
    server: document.getElementById('cServer').value,
    username: document.getElementById('cUser').value,
    password: document.getElementById('cPass').value,
    secure_only: document.getElementById('cSecure').checked,
    include_child_sites: document.getElementById('cChild').checked,
  });
});

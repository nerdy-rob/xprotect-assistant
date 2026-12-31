// The page on a phone, which PhoneServer.cs serves: sign in with an XProtect account, then view only.
// What a phone may do is decided there; this file only leaves out what would not work.
// On the PC: a line that says phone access is on, and who can be signed out.

const phoneDlg = document.getElementById('phoneDlg');
const phoneError = document.getElementById('phoneError');
const phoneBar = document.getElementById('phoneBar');

/** True when the page can start: always on the PC, and on a phone once it is signed in. */
async function startPhone() {
  let s;
  try { s = await fetch('/api/status').then(r => r.json()); } catch { return true; }
  if (!s.phone) return true;
  phone = s.phone;
  document.getElementById('repTitle').textContent = 'Reports';
  document.getElementById('repHint').textContent = 'Built-in reports that run without the AI model.';
  if (phone.signed_in) return true;
  openPhoneSignIn();
  return false;
}

function openPhoneSignIn() {
  document.getElementById('phonePlain').hidden = phone.https;
  statusEl.textContent = 'Not signed in';
  if (!phoneDlg.open) phoneDlg.showModal();
  fillSignIn();
}

/** The second QR code on the PC opens this page with #user=...&kind=... The part after # never leaves the phone. */
function fillSignIn() {
  const link = new URLSearchParams(location.hash.slice(1)), user = link.get('user');
  if (!user) return;
  document.getElementById('pUser').value = user.slice(0, 200);
  document.querySelector(`input[name=pKind][value=${link.get('kind') === 'basic' ? 'basic' : 'windows'}]`).checked = true;
  document.getElementById('pPass').focus();
}
window.addEventListener('hashchange', () => { if (phoneDlg.open) fillSignIn(); });
phoneDlg.addEventListener('cancel', e => e.preventDefault());

/** After an hour without use, or when the PC signed this phone out. Reloading clears what was on the page. */
function phoneSignedOut() { location.reload(); }

document.getElementById('phoneForm').addEventListener('submit', async e => {
  e.preventDefault();
  const go = document.getElementById('phoneGo'), pass = document.getElementById('pPass');
  phoneError.hidden = true;
  go.disabled = true; go.textContent = 'Signing in…';
  try {
    await api('POST', '/api/phone/signin', { username: document.getElementById('pUser').value, password: pass.value,
      basic: document.querySelector('input[name=pKind]:checked').value === 'basic' });
    location.reload();
  } catch (err) {
    phoneError.textContent = String(err.message || err);
    phoneError.hidden = false;
    go.disabled = false; go.textContent = 'Sign in';
  }
  pass.value = '';
});

/** The status line on a phone. */
function phoneStatus(s, c) {
  if (!s.phone.signed_in) { phoneSignedOut(); return null; }
  connInfo = c; connected = c.connected;
  document.getElementById('version').textContent = 'View only';
  statusEl.textContent = '';
  const line = el('div', null, phone.user);
  const out = el('button', 'linkbtn', 'Sign out');
  out.type = 'button';
  out.onclick = async () => { out.disabled = true; try { await api('POST', '/api/phone/signout'); } catch { } location.reload(); };
  line.append(out);
  statusEl.append(line);
  return c;
}

/** On the PC. */
async function loadPhones() {
  let p;
  try { p = await api('GET', '/api/phones'); } catch { return; }
  phoneBar.hidden = !p.on;
  if (!p.on) return;
  phoneBar.textContent = '';
  const row = el('div');
  if (p.error) row.append(el('span', 'u-bad', p.error));
  else {
    row.append(el('span', null, `Phone access is on${p.https ? '' : ' (not encrypted)'}: ${p.addresses.join(' or ') || 'starting…'}. Signed in: ${p.signed_in}.`));
    if (p.addresses.length) {
      const q = el('button', null, 'Show QR codes');
      q.type = 'button';
      q.onclick = () => openQr(p.addresses);
      row.append(q);
    }
    if (p.signed_in) {
      const b = el('button', null, 'Sign all phones out');
      b.type = 'button';
      b.onclick = async () => { b.disabled = true; try { await api('POST', '/api/phones/signout'); } catch { } loadPhones(); };
      row.append(b);
    }
  }
  phoneBar.append(row);
}

// ---- QR codes, drawn on this page so that no address or user name goes to another site
const qrDlg = document.getElementById('qrDlg');
const qrAddress = document.getElementById('qrAddress');
const qrUser = document.getElementById('qrUser');
const qrKind = document.getElementById('qrKind');

function openQr(addresses) {
  qrAddress.textContent = '';
  for (const a of addresses) qrAddress.append(new Option(a, a));
  document.getElementById('qrAddressField').hidden = addresses.length < 2;
  // Starts with the account this PC is connected with, when that has a user name
  const now = connInfo && (connInfo.recent || []).find(r => r.profile === connInfo.profile);
  qrUser.value = now && now.username || '';
  qrKind.value = now && now.auth === 'basic' ? 'basic' : 'windows';
  drawQrs();
  qrDlg.showModal();
}

function drawQrs() {
  const page = qrAddress.value + '/', user = qrUser.value.trim();
  drawQr('qrPage', page, 'QR code of the web page');
  document.getElementById('qrPageLink').textContent = qrAddress.value;
  if (user) drawQr('qrSignIn', `${page}#${new URLSearchParams({ user, kind: qrKind.value })}`, `QR code of the connection details for ${user}`);
  else document.getElementById('qrSignIn').replaceChildren(el('span', null, 'Enter a user name below to make this code.'));
}

function drawQr(id, text, label) {
  const code = qrcode(0, 'M');
  code.addData(text);
  code.make();
  const n = code.getModuleCount(), ns = 'http://www.w3.org/2000/svg';
  let d = '';
  for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (code.isDark(y, x)) d += `M${x} ${y}h1v1h-1z`;
  const svg = document.createElementNS(ns, 'svg'), path = document.createElementNS(ns, 'path');
  svg.setAttribute('viewBox', `-4 -4 ${n + 8} ${n + 8}`);   // scanners need a white edge of 4 squares
  svg.setAttribute('shape-rendering', 'crispEdges');
  svg.setAttribute('role', 'img');
  svg.setAttribute('aria-label', label);
  path.setAttribute('d', d);
  svg.append(path);
  document.getElementById(id).replaceChildren(svg);
}
qrAddress.onchange = qrUser.oninput = qrKind.onchange = drawQrs;
document.getElementById('qrClose').onclick = () => qrDlg.close();

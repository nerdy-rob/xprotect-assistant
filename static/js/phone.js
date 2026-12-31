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
}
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
    if (p.signed_in) {
      const b = el('button', null, 'Sign all phones out');
      b.type = 'button';
      b.onclick = async () => { b.disabled = true; try { await api('POST', '/api/phones/signout'); } catch { } loadPhones(); };
      row.append(b);
    }
  }
  phoneBar.append(row);
}

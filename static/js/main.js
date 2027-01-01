// Starts the page. Loaded last, once everything above exists.

// An open tab keeps the page of the version it came from. After an update, the dashboard loads the new one by itself,
// and so does the page that started the update; the chat asks first, because reloading clears it.
const updateBar = document.getElementById('updateBar');
let pageVersion = null;
async function checkVersion() {
  let s;
  try { s = await fetch('/api/status').then(r => r.json()); } catch { return; }   // the app is not running just now
  const version = s.version;
  if (phone && phone.signed_in && s.phone && !s.phone.signed_in) { phoneSignedOut(); return; }
  if (!version) return;
  pageVersion = pageVersion || version;
  if (version === pageVersion || !updateBar.hidden) return;
  if (updateStarted || dashOn && !document.querySelector('dialog[open]')) { location.reload(); return; }
  const b = el('button', null, 'Reload');
  b.type = 'button'; b.onclick = () => location.reload();
  updateBar.append(el('span', null, 'XProtect Assistant was updated. Reload this page to use the new version. This clears the chat on this page.'), b);
  updateBar.hidden = false;
}
document.addEventListener('visibilitychange', () => { if (!document.hidden) checkVersion(); });

async function init() {
  checkVersion(); setInterval(checkVersion, 30000);
  if (!await startPhone()) return;   // on a phone, everything waits for the sign-in
  renderEmpty();
  loadReports();
  if (location.hash === '#dashboard') showView(true);
  startGlance();
  loadUpdate(); setInterval(() => { if (appBar.hidden) loadUpdate(); }, 600000);
  const c = await loadStatus();
  renderRecent(c ? c.recent : []);
  if (c && c.recent && c.recent.length) prefill(c.recent[0]);
  if (!c || !c.connected) openConn();
  openLinkedSettings();   // after the connection window, so it is on top of that
}

if (onTouch) input.blur();
init();

// Updates of the app itself (AppUpdate.cs): a strip under the header offers a newer release, shows what is new, and
// follows the download and install. Only on the PC; a phone never sees it and cannot start one.
const appBar = document.getElementById('appBar');
const checkBtn = document.getElementById('checkUpdate');
let appTimer = null;
let updateStarted = false;   // started from this page, so it reloads by itself when the new version answers (main.js)
let notesOpen = false;

const notNow = {
  get() { try { return localStorage.getItem('xpaNotNow'); } catch { return null; } },
  set(v) { try { v ? localStorage.setItem('xpaNotNow', v) : localStorage.removeItem('xpaNotNow'); } catch { } },
};

async function loadUpdate(path) {
  if (phone) return null;
  clearTimeout(appTimer);
  let u;
  try {
    const r = await fetch('/api/update' + (path || ''), path ? { method: 'POST' } : undefined);
    u = await r.json();
    if (!r.ok) throw new Error(u.detail);
  } catch {
    // The app is away while Windows replaces it. checkVersion notices when the new version answers.
    if (updateStarted) { checkVersion(); appTimer = setTimeout(loadUpdate, 2000); }
    return null;
  }
  checkBtn.hidden = false;
  updateStarted = u.state !== 'idle';
  renderUpdate(u);
  if (u.state !== 'idle') appTimer = setTimeout(loadUpdate, 1000);
  else if (!u.checked) appTimer = setTimeout(loadUpdate, 30000);   // the app looks shortly after it starts
  return u;
}

function renderUpdate(u) {
  const button = (label, click) => { const b = el('button', null, label); b.type = 'button'; b.onclick = () => click(b); return b; };
  const post = path => b => { b.disabled = true; loadUpdate(path); };
  appBar.textContent = '';
  appBar.hidden = u.state === 'idle' && !u.error && (!u.available || notNow.get() === u.latest);
  if (appBar.hidden) return;
  if (u.state === 'downloading') {
    const pct = u.size ? Math.min(100, Math.floor(u.done / u.size * 100)) : 0;
    const bar = el('progress');
    bar.max = 100; bar.value = pct; bar.setAttribute('aria-label', 'Downloading the new version');
    appBar.append(el('span', null, `Downloading version ${u.latest}: ${pct}%`), bar, button('Stop', post('/cancel')));
    return;
  }
  if (u.state === 'waiting') {
    appBar.append(el('span', null, `Version ${u.latest} is ready. Waiting for a running script to finish first.`), button('Stop', post('/cancel')));
    return;
  }
  if (u.state === 'installing') {
    appBar.append(el('span', null, `Installing version ${u.latest}. Windows asks for administrator approval; if you do not see that, look for it on the taskbar. The app then restarts and this page reloads by itself.`));
    return;
  }
  if (u.error) appBar.append(el('span', 'bad', u.error));
  if (!u.available) { appBar.append(button('Close', () => { appBar.hidden = true; })); return; }
  appBar.append(el('span', null, `XProtect Assistant ${u.latest} is available. You have ${u.current.replace(/-build\.(\d+)$/, ' (build $1)')}.`));
  if (u.can_install) {
    const b = button(`Update (${Math.round(u.size / 1e6)} MB)`, post('/install'));
    b.title = 'Downloads and installs it, and restarts the app. This clears the chat on this page.';
    appBar.append(b);
  }
  if (u.notes) {
    const b = button("What's new", () => { notesOpen = !notesOpen; renderUpdate(u); });
    b.setAttribute('aria-expanded', String(notesOpen));
    appBar.append(b);
  }
  appBar.append(button('Not now', () => { notNow.set(u.latest); appBar.hidden = true; }));
  if (u.page) {
    const link = el('a', null, u.can_install ? 'Release page' : 'Download it from the release page');
    link.href = u.page; link.target = '_blank'; link.rel = 'noreferrer';
    appBar.append(link);
  }
  if (u.notes && notesOpen) appBar.append(releaseNotes(u.notes));
}

/** The changelog's own small part of Markdown: bullets that run over several lines, **bold** and `code`. */
function releaseNotes(text) {
  const box = el('div', 'notes');
  let list = null, item = '';
  const rich = (node, s) => s.split(/(\*\*[^*]+\*\*|`[^`]+`)/).forEach(t => {
    if (/^\*\*.+\*\*$/.test(t)) node.append(el('strong', null, t.slice(2, -2)));
    else if (/^`.+`$/.test(t)) node.append(el('code', null, t.slice(1, -1)));
    else if (t) node.append(t);
  });
  const flush = () => { if (item) { const li = el('li'); rich(li, item); list.append(li); item = ''; } };
  for (const line of text.split('\n')) {
    if (/^- /.test(line)) { flush(); if (!list) { list = el('ul'); box.append(list); } item = line.slice(2); }
    else if (item && line.trim()) item += ' ' + line.trim();
    else { flush(); if (line.trim()) { list = null; const p = el('p'); rich(p, line.replace(/^#+ /, '')); box.append(p); } }
  }
  flush();
  return box;
}

checkBtn.onclick = async () => {
  checkBtn.disabled = true; checkBtn.textContent = 'Checking…';
  notNow.set(null);
  const u = await loadUpdate('/check');
  checkBtn.disabled = false;
  checkBtn.textContent = u && !u.error && !u.available ? 'Up to date' : 'Check for updates';
  if (checkBtn.textContent === 'Up to date') setTimeout(() => { checkBtn.textContent = 'Check for updates'; }, 5000);
};

// The settings window. The app says which settings there are and what they may be (SettingsEditor.cs); this file draws
// them, sends only what was changed, and never gets a saved key or password back. Not on phones.
const setDlg = document.getElementById('setDlg');
const setTabs = document.getElementById('setTabs');
const setBody = document.getElementById('setBody');
const setSave = document.getElementById('setSave');
const setError = document.getElementById('setError');
const setNote = document.getElementById('setNote');
let setFields = {};      // by key: { item, row, get(), was }
let setSection = 'AI';
const setRestart = document.getElementById('setRestart');
let setSaving = false;

/** A line in the header that says what is missing, with the way to fix it. */
function fixInSettings(text, section) {
  const line = el('div', 'warn', text), b = el('button', 'linkbtn', 'Settings');
  b.type = 'button'; b.onclick = () => openSettings(section);
  line.append(b);
  return line;
}

async function openSettings(section) {
  if (phone) return;
  if (section) setSection = section;
  setError.hidden = setNote.hidden = true;
  if (!setDlg.open) { setBody.textContent = ''; setDlg.showModal(); }
  try { drawSettings(await api('GET', '/api/settings')); } catch (e) { setFailed(e); }
}

/** The tray icon and the Start menu open the page with #settings at the end. */
function openLinkedSettings() {
  if (location.hash !== '#settings') return;
  window.history.replaceState(null, '', location.pathname);   // `history` is the chat's (core.js)
  openSettings();
}
window.addEventListener('hashchange', () => { if (pageVersion) openLinkedSettings(); });

function setFailed(e) { setError.textContent = String(e.message || e); setError.hidden = false; }

function drawSettings(s) {
  setFields = {};
  setTabs.textContent = setBody.textContent = '';
  const sections = [...new Set(s.items.map(i => i.section))];
  if (!sections.includes(setSection)) setSection = sections[0];
  for (const name of sections) {
    const tab = el('button', null, name);
    tab.type = 'button'; tab.role = 'tab'; tab.id = 'setTab' + name;
    tab.onclick = () => { setSection = name; setBody.scrollTop = 0; syncSettings(); };
    setTabs.append(tab);
    const panel = el('section', 'set-panel');
    panel.role = 'tabpanel'; panel.dataset.section = name; panel.setAttribute('aria-labelledby', tab.id);
    for (const item of s.items.filter(i => i.section === name)) panel.append(drawSetting(item));
    if (name === 'AI') panel.append(localModelLine(), connectionCheck());
    if (name === 'General') panel.append(emailLine());
    setBody.append(panel);
  }
  const b = el('button', 'discard', 'Restart now');
  b.type = 'button'; b.onclick = () => restartApp(b);
  setRestart.replaceChildren(el('span', null, 'Saved. One of the changes needs a restart of XProtect Assistant.'), b);
  setRestart.hidden = !s.restart;
  syncSettings();
}

function drawSetting(item) {
  const row = el('div', 'set-row'), id = 'set-' + item.key;
  const field = { item, row, was: item.value };
  setFields[item.key] = field;
  const help = item.help ? el('p', 'hint', item.help) : null;
  if (help) help.id = id + '-help';
  let box;
  if (item.kind === 'switch') {
    const label = el('label', 'set-switch');
    box = el('input'); box.type = 'checkbox'; box.checked = item.value === '1';
    label.append(box, el('span', null, item.label));
    row.append(label);
    field.get = () => box.checked ? '1' : '0';
  } else if (item.choices && item.choices.some(c => c.help)) {
    const set = el('fieldset', 'set-choices');
    set.append(el('legend', null, item.label));
    for (const c of item.choices) {
      const label = el('label'), radio = el('input'), text = el('span', null, c.label);
      radio.type = 'radio'; radio.name = id; radio.value = c.value; radio.checked = c.value === item.value;
      text.append(el('small', null, c.help));
      label.append(radio, text);
      set.append(label);
    }
    set.disabled = item.fixed;
    row.append(set);
    field.get = () => set.querySelector('input:checked').value;
  } else {
    const label = el('label', 'set-label', item.label), line = el('div', 'set-line');
    label.htmlFor = id;
    if (item.choices) {
      box = el('select');
      for (const c of item.choices) box.append(new Option(c.label, c.value));
      box.value = item.value;
    } else {
      box = el('input');
      box.type = item.kind === 'secret' ? 'password' : 'text';
      box.spellcheck = false;
      box.value = item.value;
      if (item.kind === 'secret') { box.autocomplete = 'new-password'; box.placeholder = item.saved && !item.unreadable ? 'Saved (leave empty to keep it)' : ''; }
      else box.placeholder = item.default;
      if (item.kind === 'number') { box.inputMode = 'decimal'; box.classList.add('short'); }
    }
    line.append(box);
    if (item.unit) line.append(el('span', 'set-unit', item.unit));
    if (item.kind === 'file' || item.kind === 'folder') {
      const b = el('button', 'discard', 'Browse…');
      b.type = 'button'; b.disabled = item.fixed;
      b.onclick = async () => {
        b.disabled = true; setError.hidden = true;
        try { const r = await api('POST', '/api/settings/browse', { key: item.key }); if (r.path) { box.value = r.path; syncSettings(); } } catch (e) { setFailed(e); }
        b.disabled = false;
      };
      line.append(b);
    }
    if (item.kind === 'secret' && item.saved && !item.fixed) {
      const b = el('button', 'discard', 'Remove');
      b.type = 'button';
      b.setAttribute('aria-label', `Remove the saved ${item.label}`);
      b.onclick = () => {
        field.remove = !field.remove;
        b.textContent = field.remove ? 'Keep' : 'Remove';
        b.setAttribute('aria-label', `${b.textContent} the saved ${item.label}`);
        box.value = ''; box.disabled = field.remove;
        box.placeholder = field.remove ? 'Removed when you save' : 'Saved (leave empty to keep it)';
        syncSettings();
      };
      line.append(b);
    }
    row.append(label, line);
    if (item.unreadable) row.append(el('p', 'set-bad', 'The saved one cannot be read by this Windows user. Enter it again.'));
    field.get = () => box.value.trim();
  }
  if (box) {
    box.id = id; box.disabled = item.fixed;
    if (help) box.setAttribute('aria-describedby', help.id);
  }
  if (help) row.append(help);
  if (item.fixed) row.append(el('p', 'hint', `Set by the Windows environment variable ${item.key}, so it cannot be changed here.`));
  return row;
}

/** Whether the built-in model is on this PC. Downloading it goes on in the strip at the top of the page (model.js). */
function localModelLine() {
  const row = el('div', 'set-row set-local'), text = el('span', null, 'Looking for the model…');
  row.append(text);
  api('GET', '/api/model').then(m => {
    const size = (m.size / 1e9).toFixed(1);
    const busy = m.state !== 'idle';
    text.textContent = busy ? 'The model is being downloaded. Close this window to see how far it is.'
      : m.up_to_date ? 'The model is on this PC.'
      : m.installed ? `A newer model is available (${size} GB). The current one works until then.`
      : `The model is not on this PC yet. It is a one-time download of ${size} GB.`;
    if (busy || m.up_to_date) return;
    const b = el('button', 'discard', 'Download');
    b.type = 'button';
    b.onclick = async () => {
      b.disabled = true;
      if (!await saveSettings()) { b.disabled = false; return; }
      await loadModel('/download');
      setDlg.close();
    };
    row.append(b);
  }, () => { text.textContent = ''; });
  return row;
}

/** Tries the key and the address, and offers the models that came back as suggestions. */
function connectionCheck() {
  const row = el('div', 'set-row set-check'), b = el('button', 'discard', 'Check connection'), said = el('span');
  said.setAttribute('role', 'status');
  b.type = 'button';
  b.onclick = async () => {
    // Saving draws the window again, so the answer goes to the new line
    b.disabled = true; said.textContent = 'Checking…';
    if (!await saveSettings()) { b.disabled = false; said.textContent = ''; return; }
    const now = setBody.querySelector('.set-check'), out = now.querySelector('span'), again = now.querySelector('button');
    again.disabled = true; out.textContent = 'Checking…'; out.className = '';
    try {
      const r = await api('POST', '/api/settings/check');
      const key = setFields.AI_PROVIDER.get() === 'anthropic' ? 'ANTHROPIC_MODEL' : 'OPENAI_MODEL';
      const list = el('datalist');
      list.id = 'setModels';
      for (const m of r.models) list.append(new Option(m, m));
      now.append(list);
      document.getElementById('set-' + key).setAttribute('list', list.id);
      out.className = r.found ? 'set-good' : 'set-bad';
      out.textContent = r.found ? 'It works.' : r.models.length ? `Connected, but this server has no model called ${setFields[key].get() || setFields[key].item.default}. Choose one from the list in the Model box.`
        : 'Connected, but the server lists no models.';
    } catch (e) { out.className = 'set-bad'; out.textContent = String(e.message || e); }
    again.disabled = false;
  };
  row.append(b, said);
  return row;
}

function emailLine() {
  const row = el('div', 'set-row'), b = el('button', 'discard', 'Email for scheduled reports…');
  b.type = 'button';
  b.onclick = () => { setDlg.close(); if (!schDlg.open) schDlg.showModal(); openEmail('settings'); };
  row.append(b);
  return row;
}

const changedSettings = () => Object.values(setFields).filter(f => !f.item.fixed && (f.remove || f.get() !== f.was));

/** Shows the chosen section, and in it the settings that belong to the choices made. */
function syncSettings() {
  for (const t of setTabs.children) { const on = t.id === 'setTab' + setSection; t.setAttribute('aria-selected', String(on)); }
  for (const p of setBody.querySelectorAll('.set-panel')) p.hidden = p.dataset.section !== setSection;
  for (const f of Object.values(setFields)) {
    if (!f.item.when) continue;
    const [key, value] = f.item.when.split('=');
    f.row.hidden = setFields[key].get() !== value;
  }
  const ai = setFields.AI_PROVIDER.get();
  setBody.querySelector('.set-local').hidden = ai !== 'local';
  setBody.querySelector('.set-check').hidden = ai === 'local';
  setSave.disabled = setSaving || !changedSettings().length;
}

/** True when everything is saved, also when there was nothing to save. */
async function saveSettings() {
  const changed = changedSettings();
  setError.hidden = setNote.hidden = true;
  if (!changed.length) return true;
  setSaving = true; setSave.disabled = true; setSave.textContent = 'Saving…';
  let ok = false;
  try {
    const s = await api('POST', '/api/settings', { values: Object.fromEntries(changed.map(f => [f.item.key, f.remove ? null : f.get()])) });
    ok = true;
    drawSettings(s);
    if (s.problem) setFailed(new Error(s.problem));
    else if (!s.restart) { setNote.textContent = 'Saved. The changes are in use now.'; setNote.hidden = false; }
    loadStatus(); loadGlance(); loadDash();
  } catch (e) { setFailed(e); }
  setSaving = false; setSave.textContent = 'Save';
  syncSettings();
  return ok;
}

/** Restarts the app and follows it, also to another port. */
async function restartApp(b) {
  b.disabled = true; setError.hidden = true;
  let r;
  try { r = await api('POST', '/api/settings/restart'); } catch (e) { setFailed(e); b.disabled = false; return; }
  setRestart.replaceChildren(el('span', null, 'Restarting…'));
  setSave.disabled = true;
  await new Promise(done => setTimeout(done, 3000));   // the old one has to go first
  for (let i = 0; i < 60; i++) {
    // no-cors: on another port the answer cannot be read, only that there is one
    try { await fetch(r.url + '/api/status', { mode: 'no-cors', cache: 'no-store' }); location.replace(r.url + '/'); if (r.url === location.origin) location.reload(); return; } catch { }
    await new Promise(done => setTimeout(done, 1000));
  }
  setRestart.replaceChildren(el('span', 'set-bad', `It did not come back. Start XProtect Assistant from the Start menu, then open ${r.url}.`));
}

setBody.addEventListener('input', syncSettings);
setBody.addEventListener('change', syncSettings);
document.getElementById('setForm').addEventListener('submit', e => { e.preventDefault(); if (!setSaving) saveSettings(); });
document.getElementById('setClose').onclick = () => setDlg.close();
document.getElementById('setFile').onclick = async () => {
  try { await api('POST', '/api/settings/file'); setNote.textContent = 'The file opens in Notepad. Restart XProtect Assistant after changing it there.'; setNote.hidden = false; } catch (e) { setFailed(e); }
};
document.getElementById('openSettings').onclick = () => openSettings();
document.getElementById('connSettings').onclick = () => openSettings();

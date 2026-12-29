// ---- Scheduled reports: a list, and a wizard (report, inputs, folder, frequency, review)
const schDlg = document.getElementById('schDlg');
const schList = document.getElementById('schList');
const schWizard = document.getElementById('schWizard');
let SCH = { default_folder: '', start_with_windows: false };
document.getElementById('schClose').onclick = () => schDlg.close();
document.getElementById('schNew').onclick = () => startWizard();

function when(ts) {
  if (!ts) return '';
  const d = new Date(ts * 1000), now = new Date();
  const day = d.toDateString() === now.toDateString() ? 'today'
    : d.toDateString() === new Date(now.getTime() + 86400000).toDateString() ? 'tomorrow'
    : d.toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short' });
  return `${day} ${d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`;
}

async function openSchedules() {
  if (!connected) { openConn(); return; }
  schWizard.hidden = true; schEmail.hidden = true; schList.hidden = false;
  if (!schDlg.open) schDlg.showModal();
  await refreshSchedules();
}

async function refreshSchedules() {
  const box = document.getElementById('schItems'), err = document.getElementById('schListError');
  err.hidden = true;
  try { SCH = await api('GET', '/api/schedules'); }
  catch (e) { err.textContent = String(e.message || e); err.hidden = false; return; }
  box.textContent = '';
  if (!SCH.schedules.length) {
    box.append(el('p', 'sch-empty', 'No scheduled reports yet. Click New schedule to set one up.'));
    return;
  }
  SCH.schedules.forEach(s => {
    const row = el('div', 'sch-row' + (s.enabled ? '' : ' paused'));
    const head = el('div');
    head.append(el('b', null, s.report_label));
    head.append(document.createTextNode(' · ' + s.when + (s.enabled ? '' : ' (paused)')));
    row.append(head);
    if (s.shown.length) row.append(el('div', 'sch-meta', s.shown.join(' · ')));
    row.append(el('div', 'sch-meta', `${s.server} · saves to ${s.folder}` + (s.email_to && s.email_to.length ? ` · emails ${s.email_to.join(', ')}` : '')));
    const status = s.running ? 'Running now…'
      : (s.enabled && s.next_run ? `Next run ${when(s.next_run)}` : 'Paused');
    row.append(el('div', 'sch-meta', status));
    if (s.last_run) row.append(el('div', 'sch-meta sch-last ' + (s.last_ok ? 'ok' : 'bad'), `Last run ${when(s.last_run)}: ${s.last_message}`));
    const btns = el('div', 'sch-btns');
    const act = (label, what, cls) => {
      const b = el('button', cls || null, label); b.type = 'button';
      b.onclick = async () => {
        if (what === 'delete' && !confirmDelete(row, b)) return;
        btns.querySelectorAll('button').forEach(x => x.disabled = true);
        if (what === 'run') b.textContent = 'Running…';
        try { await api('POST', `/api/schedules/${s.id}/${what}`); }
        catch (e) { err.textContent = String(e.message || e); err.hidden = false; }
        refreshSchedules();
      };
      btns.append(b);
    };
    act('Run now', 'run');
    act(s.enabled ? 'Pause' : 'Resume', s.enabled ? 'pause' : 'resume');
    act('Delete', 'delete', 'danger');
    row.append(btns);
    box.append(row);
  });
}

// Delete asks once on the button itself (no browser pop-up): the first click arms it, the second deletes.
function confirmDelete(row, b) {
  if (b.dataset.armed) return true;
  b.dataset.armed = '1'; b.textContent = 'Click again to delete';
  setTimeout(() => { if (b.isConnected) { delete b.dataset.armed; b.textContent = 'Delete'; } }, 4000);
  return false;
}

const WIZ_STEPS = ['Report', 'Options', 'Save to', 'How often', 'Check'];
let WIZ = null;

function startWizard() {
  loadEmail();
  WIZ = { step: 0, rep: null, values: {}, shown: [], folder: SCH.default_folder || '', email: '',
          freq: { kind: 'weekdays', time: '07:30', day: 1, every: 4 }, startup: !SCH.start_with_windows };
  schList.hidden = true; schWizard.hidden = false;
  showStep();
}

// A schedule asked for in the chat: the wizard opens filled in, at the first step that still needs something.
async function openScheduleFrom(s) {
  await openSchedules();
  await loadEmail();
  const rep = reportById(s.report);
  if (!rep || !schDlg.open) return;
  startWizard();
  WIZ.rep = rep; WIZ.freq = { ...WIZ.freq, ...s.frequency };
  if (s.folder) WIZ.folder = s.folder;
  WIZ.email = s.email_to || '';
  const steps = stepList();
  const missing = rep.params.some(p => p.required && p.type !== 'choice' && !p.default) ? 'Options'
    : WIZ.email && !EMAIL.configured ? 'Save to' : 'Check';
  WIZ.step = steps.indexOf(missing);
  showStep();
}

function stepList() { return WIZ.rep && !WIZ.rep.params.length ? WIZ_STEPS.filter(x => x !== 'Options') : WIZ_STEPS; }

function showStep() {
  const steps = stepList(), name = steps[WIZ.step];
  const bar = document.getElementById('schSteps'); bar.textContent = '';
  steps.forEach((t, i) => bar.append(el('span', i === WIZ.step ? 'on' : i < WIZ.step ? 'done' : '', `${i + 1}. ${t}`)));
  const box = document.getElementById('schStep'), err = document.getElementById('schError');
  box.textContent = ''; err.hidden = true;
  const next = document.getElementById('schNext');
  next.textContent = name === 'Check' ? 'Save schedule' : 'Next';
  next.disabled = false;
  document.getElementById('schBack').textContent = WIZ.step === 0 ? 'Cancel' : 'Back';
  WIZ.collect = null;

  if (name === 'Report') {
    box.append(el('p', 'hint', 'Which report should run? Only reports that read information can be scheduled.'));
    REPORT_GROUPS.forEach(g => {
      const items = REPORT_LIST.filter(r => r.group === g && !r.changes);
      if (!items.length) return;
      const sec = el('section', 'rep-group'); sec.append(el('h3', null, g));
      const grid = el('div', 'rep-grid');
      items.forEach(rep => {
        const b = el('button', 'rep-item'); b.type = 'button';
        b.append(document.createTextNode(rep.label)); b.append(el('small', null, rep.explanation));
        if (WIZ.rep && WIZ.rep.id === rep.id) b.style.borderColor = 'var(--accent)';
        b.onclick = () => { if (!WIZ.rep || WIZ.rep.id !== rep.id) { WIZ.values = {}; WIZ.shown = []; } WIZ.rep = rep; WIZ.step++; showStep(); };
        grid.append(b);
      });
      sec.append(grid); box.append(sec);
    });
    next.disabled = !WIZ.rep;
    WIZ.collect = () => !!WIZ.rep;
  } else if (name === 'Options') {
    box.append(el('p', 'hint', `${WIZ.rep.label}: ${WIZ.rep.explanation} Periods such as "last 24 hours" count back from each run.`));
    const holder = el('div'); box.append(holder);
    const inputs = buildFields(WIZ.rep.params, holder, err, WIZ.values);
    WIZ.collect = () => {
      const got = collectFields(inputs, err);
      if (!got) return false;
      WIZ.values = got.params; WIZ.shown = got.shown; return true;
    };
  } else if (name === 'Save to') {
    box.append(el('p', 'hint', 'Each run makes its own folder here, named after the report and the time, with report.html (open it, or print it to PDF), output.txt and the report\'s CSV files.'));
    const row = el('div', 'folder-row');
    const lab = el('label', 'field', 'Folder');
    const inp = document.createElement('input'); inp.type = 'text'; inp.value = WIZ.folder; inp.spellcheck = false;
    inp.placeholder = 'C:\\Reports or \\\\server\\share\\Reports';
    lab.append(inp); row.append(lab);
    const browse = el('button', null, 'Browse…'); browse.type = 'button';
    browse.title = 'Opens the Windows folder picker on this PC';
    browse.onclick = async () => {
      browse.disabled = true; browse.textContent = 'Choose in the folder window…';
      try { const r = await api('POST', '/api/schedules/browse', { folder: inp.value }); if (r.folder) inp.value = r.folder; }
      catch (e) { err.textContent = String(e.message || e); err.hidden = false; }
      browse.disabled = false; browse.textContent = 'Browse…'; inp.focus();
    };
    row.append(browse); box.append(row);
    const emLab = el('label', 'field', 'Also email each run to (optional, separate addresses with commas)');
    const em = document.createElement('input'); em.type = 'text'; em.value = WIZ.email; em.spellcheck = false;
    em.placeholder = 'security-team@example.com';
    emLab.append(em); box.append(emLab);
    const emNote = el('p', 'hint'); box.append(emNote);
    const emSetup = () => {
      emNote.textContent = '';
      if (EMAIL.configured) { emNote.textContent = `Sent from ${EMAIL.sender} through Brevo, with the report attached.`; return; }
      emNote.append(document.createTextNode('Email is not set up yet. '));
      const a = el('a', null, 'Set up email'); a.href = '#';
      a.onclick = e => { e.preventDefault(); WIZ.folder = inp.value.trim(); WIZ.email = em.value.trim(); openEmail('wizard'); };
      emNote.append(a);
    };
    emSetup();
    setTimeout(() => inp.focus(), 50);
    WIZ.collect = () => {
      const v = inp.value.trim();
      if (!v) { err.textContent = 'Choose a folder.'; err.hidden = false; return false; }
      const e = em.value.trim();
      if (e && !EMAIL.configured) { err.textContent = 'Set up email first, or leave the email box empty.'; err.hidden = false; return false; }
      WIZ.folder = v; WIZ.email = e; return true;
    };
  } else if (name === 'How often') {
    box.append(el('p', 'hint', 'When should it run? Times are this PC\'s local time.'));
    const f = WIZ.freq;
    const kindLab = el('label', 'field', 'Repeat');
    const kind = document.createElement('select');
    [['daily', 'Every day'], ['weekdays', 'Weekdays (Monday to Friday)'], ['weekly', 'Once a week'],
     ['monthly', 'Once a month'], ['hourly', 'Every few hours']].forEach(([v, t]) => {
      const o = el('option', null, t); o.value = v; if (v === f.kind) o.selected = true; kind.append(o); });
    kindLab.append(kind); box.append(kindLab);
    const dayLab = el('label', 'field', 'Day'); const day = document.createElement('select'); dayLab.append(day); box.append(dayLab);
    const everyLab = el('label', 'field', 'Every'); const every = document.createElement('select');
    [1, 2, 3, 4, 6, 8, 12].forEach(h => { const o = el('option', null, h === 1 ? '1 hour' : `${h} hours`); o.value = h; if (h === f.every) o.selected = true; every.append(o); });
    everyLab.append(every); box.append(everyLab);
    const timeLab = el('label', 'field', 'Time'); const time = document.createElement('input'); time.type = 'time'; time.value = f.time;
    timeLab.append(time); box.append(timeLab);
    const sync = () => {
      const k = kind.value;
      day.textContent = '';
      if (k === 'weekly') ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'].forEach((t, i) => {
        const o = el('option', null, t); o.value = i; if (i === f.day) o.selected = true; day.append(o); });
      if (k === 'monthly') for (let i = 1; i <= 28; i++) { const o = el('option', null, String(i)); o.value = i; if (i === f.day) o.selected = true; day.append(o); }
      dayLab.hidden = !(k === 'weekly' || k === 'monthly');
      dayLab.firstChild.textContent = k === 'monthly' ? 'Day of the month (1 to 28, so every month has it)' : 'Day';
      everyLab.hidden = k !== 'hourly';
      timeLab.firstChild.textContent = k === 'hourly' ? 'Starting at' : 'Time';
    };
    kind.onchange = sync; sync();
    WIZ.collect = () => {
      if (!time.value) { err.textContent = 'Choose a time.'; err.hidden = false; return false; }
      WIZ.freq = { kind: kind.value, time: time.value.slice(0, 5), day: Number(day.value || 0), every: Number(every.value) };
      return true;
    };
  } else if (name === 'Check') {
    box.append(el('p', 'hint', 'Check the details, then save. You can run it straight away from the list to test it.'));
    const dl = el('dl', 'sch-review');
    const add = (k, v) => { dl.append(el('dt', null, k)); dl.append(el('dd', null, v)); };
    add('Report', WIZ.rep.label);
    if (WIZ.shown.length) add('Options', WIZ.shown.join(' · '));
    add('Server', (connInfo && (connInfo.name || connInfo.server)) || 'the current connection');
    add('Save to', WIZ.folder);
    if (WIZ.email) add('Email to', WIZ.email);
    add('How often', describeFreq(WIZ.freq));
    box.append(dl);
    if (!SCH.start_with_windows) {
      const lab = el('label', 'check');
      const cb = document.createElement('input'); cb.type = 'checkbox'; cb.checked = WIZ.startup;
      cb.onchange = () => { WIZ.startup = cb.checked; };
      lab.append(cb, el('span', null, 'Start XProtect Assistant with Windows, so scheduled reports run even after a restart (recommended).'));
      box.append(lab);
    }
    WIZ.collect = async () => {
      next.disabled = true; next.textContent = 'Saving…';
      try {
        await api('POST', '/api/schedules', { report: WIZ.rep.id, params: WIZ.values, folder: WIZ.folder, email_to: WIZ.email,
                                              frequency: WIZ.freq, start_with_windows: WIZ.startup && !SCH.start_with_windows });
      } catch (e) {
        err.textContent = String(e.message || e); err.hidden = false;
        next.disabled = false; next.textContent = 'Save schedule';
        return false;
      }
      schWizard.hidden = true; schList.hidden = false;
      refreshSchedules();
      return 'done';
    };
  }
}

function describeFreq(f) {
  const days = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
  return { daily: `Every day at ${f.time}`, weekdays: `Weekdays at ${f.time}`, weekly: `Every ${days[f.day]} at ${f.time}`,
           monthly: `On day ${f.day} of every month at ${f.time}`,
           hourly: f.every === 1 ? `Every hour from ${f.time}` : `Every ${f.every} hours from ${f.time}` }[f.kind];
}

schWizard.onsubmit = async ev => {
  ev.preventDefault();
  if (!WIZ || !WIZ.collect) return;
  const ok = await WIZ.collect();
  if (ok === 'done' || !ok) return;
  WIZ.step = Math.min(WIZ.step + 1, stepList().length - 1);
  showStep();
};
document.getElementById('schBack').onclick = () => {
  if (!WIZ || WIZ.step === 0) { schWizard.hidden = true; schList.hidden = false; refreshSchedules(); return; }
  WIZ.step--; showStep();
};

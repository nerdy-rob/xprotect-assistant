// The conversation: asking, showing a script and its output, approving, and running a report.

const EXAMPLES = [
  'List every camera with its recording server and whether it is enabled',
  'Show the status of all recording servers',
  'Disable all cameras whose name starts with "Test"',
  'Show a live snapshot from the first three cameras',
];

function renderEmpty() {
  const box = el('div', 'empty');
  box.append(el('h2', null, 'What do you want to do in XProtect?'));
  box.append(el('p', null, phone ? 'Ask in plain English. This is view only on a phone: anything that changes XProtect is done on the PC.'
    : 'Describe the task in plain English. Scripts that only read data run right away. Anything that changes or deletes waits for your approval.'));
  const chips = el('div', 'chips');
  EXAMPLES.filter(t => !phone || !t.startsWith('Disable')).forEach(t => {
    const b = el('button', 'chip', t);
    b.type = 'button';
    b.onclick = () => { input.value = t; submit(); };
    chips.append(b);
  });
  box.append(chips);
  chat.append(box);
}

function outputBlock(r, title) {
  const box = el('div', 'output');
  const ok = r.exit_code === 0 && !r.timed_out;
  const headLine = el('div', 'out-head');
  headLine.append(el('span', null, ok ? `Finished in ${r.duration}s` : (r.timed_out ? 'Timed out' : `Exited with code ${r.exit_code} after ${r.duration}s`)));
  box.append(headLine);
  const out = r.stdout.replace(/^(\s*\n)+/, '').trimEnd();   // keeps the spaces before a table's first heading
  if (out) showOutput(box, headLine, out);
  else if (!r.stderr.trim()) box.append(el('pre', 'empty-out', 'The script produced no output.'));
  if (r.stderr.trim()) box.append(el('pre', 'stderr', r.stderr.trim()));
  if (r.images && r.images.length) {
    const grid = el('div', 'shots');
    r.images.forEach(im => {
      const fig = el('figure', 'shot');
      const img = document.createElement('img');
      img.src = `data:${im.mime};base64,${im.data}`;
      img.alt = im.label;
      img.title = 'Click to enlarge';
      img.onclick = () => { fig.classList.toggle('open'); grid.classList.toggle('has-open', !!grid.querySelector('.shot.open')); };
      fig.append(img, el('figcaption', null, im.label));
      grid.append(fig);
    });
    box.append(grid);
  }
  const files = r.files || [];
  const bar = el('div', 'downloads');
  if (files.length) bar.append(document.createTextNode('Download:'));
  files.forEach(f => {
    const a = el('a', null, f.name);
    a.href = f.url; a.download = f.name;
    const ext = f.name.split('.').pop().toLowerCase();
    a.title = ext === 'csv' ? 'CSV file (opens in Excel)' : ext === 'zip' ? 'Zip file' : 'JSON file';
    a.append(el('small', null, f.rows !== null && f.rows !== undefined
      ? `${f.rows.toLocaleString()} row${f.rows === 1 ? '' : 's'}`
      : (f.size >= 1048576 ? (f.size / 1048576).toFixed(1) + ' MB' : Math.max(1, Math.round(f.size / 1024)) + ' KB')));
    bar.append(a);
  });
  if (out || (r.charts || []).length) {
    const pdf = el('button', 'mini', 'Save as PDF');
    pdf.type = 'button';
    pdf.title = 'Opens a print view of this result: choose "Save as PDF" (or Microsoft Print to PDF) as the printer';
    pdf.onclick = () => printResult(r, title);
    bar.append(pdf);
  }
  box.append(bar);
  (r.charts || []).forEach(c => box.append(chartBlock(c)));
  return box;
}

function historyText(data, result) {
  let t = data.explanation || '';
  if (data.powershell_code) t += '\n\n```powershell\n' + data.powershell_code + '\n```';
  if (data.not_run) t += '\n\n(Not run: ' + data.not_run + ')';
  if (data.preview && !result) t += '\n\nWhat it will change (not run yet):\n' + data.preview.stdout.trim().slice(0, 4000);
  if (result) {
    const out = (result.stdout + (result.stderr ? '\nERRORS:\n' + result.stderr : '')).trim();
    t += '\n\nOutput (exit code ' + result.exit_code + '):\n' + out.slice(0, 4000);
    if (result.images && result.images.length) t += '\n\n(Shown to the user as images: ' + result.images.map(i => i.label).join('; ') + ')';
    if (result.files && result.files.length) t += '\n\n(Offered as CSV downloads: ' + result.files.map(f => f.name).join(', ') + ')';
    (result.charts || []).forEach(c => {
      t += '\n\n(Shown to the user as a chart: ' + c.title + ': ' + c.items.slice(0, 40).map(i =>
        c.kind === 'capacity' ? `${i.group ? i.group + '/' : ''}${i.label} ${fmtNum(i.used)} of ${fmtNum(i.total)} ${c.unit}` : `${i.label} ${fmtNum(i.value)} ${c.unit}`).join('; ') + ')';
    });
  }
  return t;
}

let codeCount = 0;
function renderBot(data) {
  const wrap = el('div', 'msg-bot');
  if (data.explanation) wrap.append(el('div', 'explain', data.explanation));
  const entry = { role: 'assistant', content: historyText(data, data.result) };
  history.push(entry);

  if (data.powershell_code) {
    const needs = data.requires_approval;
    if (data.target) wrap.append(el('div', 'target-line', `Target: ${data.target.name}` + (data.target.recording_server ? ` on ${data.target.recording_server}` : '')));
    const card = el('div', 'code-card' + (needs ? ' changes' : ''));
    const head = el('div', 'code-head');
    head.append(el('span', 'tag', needs ? 'Changes your system. Approval needed' : data.not_run ? 'Not run' : 'Read-only. Ran automatically'));
    const copy = el('button', 'copy', 'Copy');
    copy.type = 'button';
    copy.onclick = async () => {
      try { await navigator.clipboard.writeText(data.powershell_code); copy.textContent = 'Copied'; }
      catch { copy.textContent = 'Copy failed'; }
      setTimeout(() => copy.textContent = 'Copy', 1500);
    };
    // A script that only reads is hidden until asked for. One that changes something stays open until it is approved.
    const code = el('pre', null, data.powershell_code);
    code.id = `code${++codeCount}`;
    const see = el('button', 'copy');
    see.type = 'button';
    see.setAttribute('aria-controls', code.id);
    const showCode = on => {
      code.hidden = copy.hidden = !on;
      see.textContent = on ? 'Hide code' : 'See code';
      see.setAttribute('aria-expanded', on);
    };
    see.onclick = () => showCode(code.hidden);
    showCode(needs);
    const tools = el('div', 'code-tools');
    tools.append(copy, see);
    head.append(tools);
    card.append(head, code);

    if (data.forced_reasons && data.forced_reasons.length) {
      card.append(el('div', 'reasons', 'The assistant marked this read-only, but a safety check found: ' + data.forced_reasons.join(', ') + '.'));
    }

    if (data.not_run) card.append(el('div', 'reasons', data.not_run));
    (data.warnings || []).forEach(w => card.append(el('div', 'reasons', w)));

    if (data.preview) {
      card.append(el('div', 'preview-head', 'What will change'), el('pre', 'preview', data.preview.stdout.trim()));
      if (data.preview.stderr.trim()) card.append(el('pre', 'stderr', data.preview.stderr.trim()));
    }

    const slot = el('div');
    if (needs) {
      const actions = el('div', 'actions');
      const approve = el('button', 'approve', 'Approve & Execute');
      const discard = el('button', 'discard', 'Discard');
      approve.type = discard.type = 'button';
      actions.append(approve, discard);
      card.append(actions);

      discard.onclick = () => {
        actions.remove();
        slot.append(el('div', 'explain', 'Discarded. Nothing was run.'));
        entry.content += '\n\n(User discarded this script. It was not run.)';
      };
      approve.onclick = async () => {
        approve.disabled = discard.disabled = true;
        approve.textContent = 'Running…';
        showCode(false);
        try {
          const res = await fetch('/api/execute', {
            method: 'POST', headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ approval_id: data.approval_id }),
          });
          const body = await res.json();
          if (!res.ok) throw new Error(body.detail || res.statusText);
          actions.remove();
          slot.append(outputBlock(body, data.explanation));
          if (data.report === 'enable_camera') loadUndo();
          entry.content = historyText(data, body);
        } catch (e) {
          approve.textContent = 'Approve & Execute';
          discard.disabled = false;
          showCode(true);   // still waiting for approval
          slot.append(el('div', 'error', String(e.message || e)));
        }
        toBottom();
      };
    }
    wrap.append(card, slot);
    if (data.result) slot.append(outputBlock(data.result, data.report_label ? `${data.report_label}. ${data.explanation || ''}` : data.explanation));
  }
  if (data.schedule) {
    const open = el('button', 'ask-ai', 'Check and save the schedule…');
    open.type = 'button';
    open.onclick = () => openScheduleFrom(data.schedule);
    wrap.append(open);
    openScheduleFrom(data.schedule);
  }
  if (data.open_report && reportById(data.open_report)) {
    const open = el('button', 'ask-ai', `Open ${reportById(data.open_report).label}…`);
    open.type = 'button';
    open.onclick = () => startReport(reportById(data.open_report));
    wrap.append(open);
    // after the chat is no longer busy, so the form can run the report
    setTimeout(() => openReportForm(reportById(data.open_report)), 0);
  }
  if (data.ask_ai) {
    // The wording matched a built-in report. Offer the AI model for the exact question.
    const ask = el('button', 'ask-ai', 'Not what you asked? Ask the AI instead');
    ask.type = 'button';
    if (data.schedule || data.open_report) ask.style.marginLeft = '8px';
    ask.onclick = () => {
      if (busy) return;
      ask.remove();
      const i = history.indexOf(entry);
      if (i >= 0) history.splice(i, 1);
      sendChat(null, null, null, true);
    };
    wrap.append(ask);
  }
  chat.append(wrap);
}

function disableChoose() {
  chat.querySelectorAll('.choose button').forEach(b => { b.disabled = true; });
}

function renderChoose(c) {
  const card = el('div', 'choose');
  card.append(el('p', 'q', c.question));
  c.options.forEach(o => {
    const b = el('button', 'recent-item');
    b.type = 'button';
    b.append(document.createTextNode(o.label));
    b.append(el('small', null, o.detail));
    b.onclick = () => { disableChoose(); sendChat(o.token); };
    card.append(b);
  });
  const row = el('div', 'cancel-row');
  const cancel = el('button', 'discard', 'Cancel');
  cancel.type = 'button';
  cancel.onclick = () => {
    disableChoose(); card.remove(); history.pop();
    chat.append(el('div', 'explain', 'Cancelled. Nothing was changed.'));
    toBottom();
  };
  row.append(cancel);
  card.append(row);
  chat.append(card);
}

// On a phone the answer is read from its top, and the keyboard stays away; elsewhere, go to the end and be ready to type.
function showAnswer() {
  if (!matchMedia('(max-width: 640px)').matches) toBottom();
  else [...chat.querySelectorAll('.msg-user')].pop()?.scrollIntoView();
  if (!onTouch) input.focus();
}

function setBusy(on) {
  busy = on; sendBtn.disabled = on;
  document.querySelectorAll('#quick button').forEach(b => b.disabled = on);
}

async function sendChat(targetToken, reportId, params, noReport) {
  setBusy(true);
  const running = el('div', 'running');
  running.append(el('span', 'dot'), document.createTextNode('Working…'));
  chat.append(running);
  toBottom();
  try {
    const res = await fetch('/api/chat', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ messages: history, target_token: targetToken || null, report: reportId || null,
                             params: params || null, no_report: !!noReport }),
    });
    const body = await res.json();
    running.remove();
    if (!res.ok) throw new Error(body.detail || res.statusText);
    if (body.choose) renderChoose(body.choose); else renderBot(body);
  } catch (e) {
    running.remove();
    chat.append(el('div', 'error', String(e.message || e)));
    history.pop(); // let the user retry the same message
    disableChoose();
  }
  setBusy(false);
  showAnswer();
}

async function runReport(rep, params, shown) {
  if (!connected) { openConn(); return; }
  if (busy) return;
  disableChoose();
  chat.querySelector('.empty')?.remove();
  const text = rep.label + (shown && shown.length ? ' (' + shown.join(', ') + ')' : '');
  chat.append(el('div', 'msg-user report', text));
  history.push({ role: 'user', content: text });
  await sendChat(null, rep.id, params);
}

async function submit() {
  const text = input.value.trim();
  if (!connected) { openConn(); return; }
  if (!text || busy) return;
  disableChoose();
  chat.querySelector('.empty')?.remove();
  input.value = ''; input.style.height = 'auto';
  chat.append(el('div', 'msg-user', text));
  history.push({ role: 'user', content: text });
  await sendChat(null);
}

document.getElementById('form').addEventListener('submit', e => { e.preventDefault(); submit(); });
input.addEventListener('keydown', e => {
  if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); submit(); }
});
input.addEventListener('input', () => {
  input.style.height = 'auto';
  input.style.height = Math.min(input.scrollHeight, 200) + 'px';
});

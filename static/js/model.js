// The built-in AI model: when it is not on this PC yet, or a newer one is out, a strip under the header offers the
// download, or a file fetched on another PC. Quick reports work without it.
const modelBar = document.getElementById('modelBar');
let modelTimer = null;

async function loadModel(path) {
  let m;
  try {
    const r = await fetch('/api/model' + (path || ''), path ? { method: 'POST' } : undefined);
    if (!r.ok) throw new Error();
    m = await r.json();
  } catch {
    clearTimeout(modelTimer);
    modelTimer = modelBar.hidden ? null : setTimeout(loadModel, 5000);
    return;
  }
  const wasShown = !modelBar.hidden;
  modelBar.hidden = m.up_to_date;
  if (m.up_to_date) { if (wasShown) loadStatus(); return; }
  renderModel(m);
  clearTimeout(modelTimer);
  modelTimer = m.state !== 'idle' ? setTimeout(loadModel, 1000) : m.auto ? setTimeout(loadModel, 5000) : null;
}

function renderModel(m) {
  const gb = n => (n / 1e9).toFixed(1);
  const button = (label, path) => {
    const b = el('button', null, label);
    b.type = 'button';
    b.onclick = () => { b.disabled = true; loadModel(path); };
    return b;
  };
  modelBar.textContent = '';
  if (m.state !== 'idle') {
    const pct = m.total ? Math.min(100, Math.floor(m.done / m.total * 100)) : 0;
    const what = m.state === 'checking' ? 'Checking and unpacking the AI model' : 'Downloading the AI model';
    modelBar.append(el('span', null, `${what}: ${pct}%` + (m.total ? ` (${gb(m.done)} of ${gb(m.total)} GB)` : '') + (m.installed ? '. The current one works until then.' : '')));
    const bar = el('progress');
    bar.max = 100; bar.value = pct; bar.setAttribute('aria-label', what);
    modelBar.append(bar, button('Stop', '/cancel'));
    return;
  }
  if (m.error) modelBar.append(el('span', 'bad', m.error));
  modelBar.append(el('span', null, m.installed
    ? `A newer AI model is available (${gb(m.size)} GB)${m.auto ? ' and downloads by itself' : ''}. The current one works until then.`
    : `The AI model is not on this PC yet. It is a one-time download of ${gb(m.size)} GB; quick reports work without it.`));
  modelBar.append(button('Download', '/download'), button('Use a downloaded file', '/file'));
  const link = el('a', null, 'Get the file on another PC');
  link.href = m.url; link.rel = 'noreferrer';
  modelBar.append(link);
}

// Charts in a result, and saving one as an image or its numbers as CSV.

// ---- downloads made in the browser (work offline, nothing goes back to the server)
function fileStamp() {
  const d = new Date(), p = n => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}_${p(d.getHours())}-${p(d.getMinutes())}`;
}
function slug(t) { return (t || 'chart').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 60) || 'chart'; }
function saveBlob(blob, name) {
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob); a.download = name;
  document.body.append(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(a.href), 5000);
}

function csvCell(v) {
  if (v === null || v === undefined) return '';
  const t = String(v);
  return /[",\r\n]/.test(t) ? '"' + t.replace(/"/g, '""') + '"' : t;
}
function chartCsv(c) {
  const u = c.unit ? ` (${c.unit})` : '';
  const head = c.kind === 'capacity' ? ['Group', 'Name', 'Detail', 'Used' + u, 'Total' + u, 'Used %']
                                     : ['Group', 'Name', 'Detail', 'Value' + u];
  const rows = c.items.map(i => c.kind === 'capacity'
    ? [i.group, i.label, i.detail, i.used, i.total, (i.used !== null && i.total) ? Math.round(1000 * i.used / i.total) / 10 : '']
    : [i.group, i.label, i.detail, i.value]);
  const keep = head.map((_, k) => k > 2 || rows.some(r => r[k]));   // drop empty Group/Detail columns
  const lines = [head, ...rows].map(r => r.filter((_, k) => keep[k]).map(csvCell).join(','));
  saveBlob(new Blob(['\ufeff' + lines.join('\r\n')], { type: 'text/csv' }), `${slug(c.title)}_${fileStamp()}.csv`);
}

// Draws the chart on a canvas in a light print style and saves it as a PNG.
function chartPng(c) {
  const S = 2, W = 960, pad = 24, rowH = 30, groupH = 28, labelW = 300, valW = 190;
  const unit = c.unit ? ' ' + c.unit : '';
  const col = { text: '#081927', muted: '#56636b', line: '#ced3d7', track: '#f7f7f7', ok: '#0c62ad', warn: '#f2b600', full: '#e52343' };
  const groups = new Set(c.items.map(i => i.group).filter(Boolean)).size;
  const notes = (c.notes || []);
  const H = pad * 2 + 40 + (c.kind === 'capacity' ? 24 : 0) + c.items.length * rowH + groups * groupH + notes.length * 20 + 24;
  const cv = document.createElement('canvas');
  cv.width = W * S; cv.height = H * S;
  const g = cv.getContext('2d');
  g.scale(S, S);
  g.fillStyle = '#ffffff'; g.fillRect(0, 0, W, H);
  const font = (size, weight) => `${weight || 400} ${size}px "Segoe UI", system-ui, sans-serif`;
  const fit = (t, w) => { t = String(t); if (g.measureText(t).width <= w) return t; while (t.length > 1 && g.measureText(t + '…').width > w) t = t.slice(0, -1); return t + '…'; };
  let y = pad + 20;
  g.fillStyle = col.text; g.font = font(20, 600); g.textBaseline = 'alphabetic';
  g.fillText(fit(c.title, W - pad * 2), pad, y);
  y += 22;
  g.font = font(13); g.fillStyle = col.muted;
  const max = c.kind === 'bar' ? Math.max(...c.items.map(i => i.value), 0) || 1 : 0;
  if (c.kind === 'capacity') {
    const known = c.items.filter(i => i.used !== null && i.total);
    const used = known.reduce((a, i) => a + i.used, 0), total = known.reduce((a, i) => a + i.total, 0);
    if (known.length) g.fillText(`${fmtNum(used)} of ${fmtNum(total)}${unit} used overall (${Math.round(100 * used / total)}%)`, pad, y);
    y += 24;
  }
  y += 6;
  const trackX = pad + labelW, trackW = W - pad * 2 - labelW - valW - 12;
  let group = null;
  c.items.forEach(i => {
    if (i.group && i.group !== group) {
      group = i.group; g.font = font(13, 600); g.fillStyle = col.muted;
      g.fillText(fit(group, W - pad * 2), pad, y + 18); y += groupH;
    }
    const mid = y + rowH / 2;
    g.font = font(14); g.fillStyle = col.text; g.textBaseline = 'middle';
    g.fillText(fit(i.label, labelW - 12), pad, mid);
    g.fillStyle = col.track; g.fillRect(trackX, mid - 7, trackW, 14);
    g.strokeStyle = col.line; g.strokeRect(trackX + 0.5, mid - 6.5, trackW - 1, 13);
    let text, color = col.ok, frac = 0;
    if (c.kind === 'capacity') {
      if (i.used === null || !i.total) { text = i.used === null ? `used unknown · max ${fmtNum(i.total)}${unit}` : `${fmtNum(i.used)}${unit}, no limit`; color = null; }
      else { const pct = 100 * i.used / i.total; frac = Math.min(1, pct / 100); color = pct >= 90 ? col.full : pct >= 75 ? col.warn : col.ok;
             text = `${fmtNum(i.used)} of ${fmtNum(i.total)}${unit} (${Math.round(pct)}%)`; }
    } else {
      frac = Math.max(0, i.value) / max;
      text = fmtNum(i.value) + (i.value === 1 ? unit.replace(/s$/, '') : unit);
    }
    if (color && frac > 0) { g.fillStyle = color; g.fillRect(trackX, mid - 7, Math.max(2, trackW * frac), 14); }
    g.font = font(13); g.fillStyle = col.text; g.textAlign = 'right';
    g.fillText(fit(text, valW), W - pad, mid);
    g.textAlign = 'left'; g.textBaseline = 'alphabetic';
    y += rowH;
  });
  g.font = font(12); g.fillStyle = col.muted;
  y += 14;
  notes.forEach(n => { g.fillText(fit(n, W - pad * 2), pad, y); y += 20; });
  cv.toBlob(b => saveBlob(b, `${slug(c.title)}_${fileStamp()}.png`), 'image/png');
}

function chartBlock(c) {
  const box = el('figure', 'chart');
  const head = el('div', 'chart-head');
  head.append(el('h3', null, c.title));
  const tools = el('div', 'chart-tools');
  [['PNG', 'Save this chart as an image', () => chartPng(c)], ['CSV', 'Save the numbers behind this chart', () => chartCsv(c)]]
    .forEach(([t, tip, fn]) => { const b = el('button', 'mini', t); b.type = 'button'; b.title = tip; b.onclick = fn; tools.append(b); });
  head.append(tools);
  box.append(head);
  const unit = c.unit ? ' ' + c.unit : '';
  if (c.kind === 'capacity') {
    const known = c.items.filter(i => i.used !== null && i.total);
    const used = known.reduce((a, i) => a + i.used, 0), total = known.reduce((a, i) => a + i.total, 0);
    const alerts = known.filter(i => i.used / i.total >= 0.9).length;
    box.append(el('p', 'chart-sum',
      `${c.items.length} storage${c.items.length === 1 ? '' : 's'}` +
      (known.length ? ` · ${fmtNum(used)} of ${fmtNum(total)}${unit} used overall (${Math.round(100 * used / total)}%)` : '') +
      (alerts ? ` · ${alerts} at 90% or more` : '')));
    const legend = el('div', 'chart-legend');
    [['var(--read)', 'Under 75%'], ['var(--change)', '75–90%'], ['var(--error)', '90% or more']].forEach(([col, t]) => {
      const s = el('span'); const sw = el('i'); sw.style.background = col; s.append(sw, document.createTextNode(t)); legend.append(s);
    });
    box.append(legend);
  }
  const max = c.kind === 'bar' ? Math.max(...c.items.map(i => i.value), 0) || 1 : 0;
  let group = null;
  c.items.forEach(i => {
    if (i.group && i.group !== group) { group = i.group; box.append(el('div', 'chart-group', group)); }
    const row = el('div', 'chart-row');
    const lab = el('div', 'chart-label', i.label);
    if (i.detail) lab.append(el('small', null, i.detail));
    const track = el('div', 'chart-track'), fill = el('div', 'chart-fill'), val = el('div', 'chart-val');
    if (c.kind === 'capacity') {
      if (i.used === null || !i.total) {
        track.classList.add('unknown');
        val.textContent = i.used === null ? `used unknown · max ${fmtNum(i.total)}${unit}` : `${fmtNum(i.used)}${unit} used, no limit set`;
        track.title = 'Used space could not be read' + (i.source ? ` (${i.source})` : '');
      } else {
        const pct = 100 * i.used / i.total;
        const cls = pct >= 90 ? 'full' : pct >= 75 ? 'warn' : '';
        if (cls) { fill.classList.add(cls); val.classList.add(cls); }
        fill.style.width = Math.min(100, pct).toFixed(1) + '%';
        val.textContent = `${fmtNum(i.used)} of ${fmtNum(i.total)}${unit} (${Math.round(pct)}%)`;
        track.title = `${i.label}: ${val.textContent}` + (i.source ? `\nUsed space from ${i.source}` : '');
        track.append(fill);
      }
    } else {
      fill.style.width = (100 * Math.max(0, i.value) / max).toFixed(1) + '%';
      val.textContent = fmtNum(i.value) + (i.value === 1 ? unit.replace(/s$/, '') : unit);
      track.append(fill);
    }
    track.setAttribute('role', 'img');
    track.setAttribute('aria-label', `${i.label}: ${val.textContent}`);
    row.append(lab, track, val);
    box.append(row);
  });
  if (c.notes && c.notes.length) {
    const ul = el('ul', 'chart-notes');
    c.notes.forEach(n => ul.append(el('li', null, n)));
    box.append(ul);
  }
  return box;
}

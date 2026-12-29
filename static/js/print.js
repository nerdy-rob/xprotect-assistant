// Opens a light, print-ready page of one result; the browser's print dialog saves it as a PDF.
function printResult(r, title) {
  const w = window.open('', '_blank');
  if (!w) { alert('The print view was blocked. Allow pop-ups for this page and try again.'); return; }
  const page = [...document.styleSheets].flatMap(s => [...s.cssRules]).map(r => r.cssText).join('\n');   // the page's own look
  const css = page + `
    :root { --base:#fff; --panel:#fff; --raised:#f7f7f7; --line:#ced3d7; --text:#081927; --muted:#56636b;
            --read:#0c62ad; --accent:#0099da; --change:#f2b600; --error:#e52343; --sunken:#f7f7f7; }
    h1 { border-top: 4px solid #0c62ad; padding-top: 10px; }
    html, body { height: auto; background: #fff; color: var(--text); }
    body { display: block; padding: 28px 32px; font-size: 13px; }
    h1 { font-size: 20px; margin: 0 0 4px; } .meta { color: var(--muted); margin: 0 0 4px; }
    .lead { margin: 10px 0 16px; }
    pre { white-space: pre-wrap; word-break: break-word; font: 10.5px/1.45 var(--mono); background: #f7f7f7;
          border: 1px solid var(--line); border-radius: 4px; padding: 10px 12px; margin: 12px 0; }
    .chart { border: 1px solid var(--line); border-radius: 6px; margin: 14px 0; break-inside: avoid; }
    .chart-tools, .mini { display: none !important; }
    .chart-track { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
    .chart-fill, .chart-legend i { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
    @page { margin: 14mm; }`;
  const d = w.document;
  d.open();
  d.write('<!DOCTYPE html><html><head><meta charset="utf-8"><title></title><style></style></head><body></body></html>');
  d.close();
  const heading = (title || 'XProtect report').split(/\.\s/)[0];
  d.title = `${heading} ${fileStamp()}`;
  d.querySelector('style').textContent = css;
  const b = d.body;
  const h = d.createElement('h1'); h.textContent = heading; b.append(h);
  const meta = d.createElement('p'); meta.className = 'meta';
  meta.textContent = `${connInfo && connInfo.connected ? (connInfo.name || connInfo.server) + ' · ' : ''}${new Date().toLocaleString()}`;
  b.append(meta);
  const lead = (title || '').slice(heading.length).replace(/^\.\s*/, '').trim();
  if (lead) { const p = d.createElement('p'); p.className = 'lead'; p.textContent = lead; b.append(p); }
  (r.charts || []).forEach(c => b.append(d.importNode(chartBlock(c), true)));
  const out = (r.stdout || '').trim();
  if (out) { const pre = d.createElement('pre'); pre.textContent = out; b.append(pre); }
  setTimeout(() => { w.focus(); w.print(); }, 300);
}

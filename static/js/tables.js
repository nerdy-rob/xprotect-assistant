// Tables in a script's output. PowerShell prints them as text, up to 260 characters wide, which is hard to read on a
// phone. On a small screen each row is shown as a small card instead; on a wide one the text stays as it is (reports.css).

const CARDS_FIRST = 50;

// Splits the output into parts: { text } and, where a table was understood, { text, head, rows }.
// Anything that does not look exactly like a Format-Table table stays text, so nothing is shown under a wrong heading.
function outputParts(out) {
  const lines = out.split(/\r?\n/), parts = [];
  let text = [];
  const flush = () => { const t = text.join('\n').replace(/^(\s*\n)+/, '').trimEnd(); if (t) parts.push({ text: t }); text = []; };
  for (let i = 0; i < lines.length; i++) {
    let end = i + 2;
    const isTable = i + 2 < lines.length && lines[i].trim() && /^ *-+( +-+)* *$/.test(lines[i + 1]);
    if (isTable) while (end < lines.length && lines[end].trim()) end++;
    const table = isTable && end > i + 2 && readTable(lines.slice(i, end));
    if (!table) { text.push(lines[i]); continue; }
    flush();
    parts.push({ text: lines.slice(i, end).join('\n'), ...table });
    i = end - 1;
  }
  flush();
  return parts;
}

function readTable([head, dashes, ...rows]) {
  const all = [head, ...rows];
  if (all.some(l => /[\t\u1100-\u11ff\u2e80-\ud7ff\ud800-\udfff\uf900-\ufaff\uff00-\uff60]/.test(l))) return null;   // characters that take two places
  const marks = [...dashes.matchAll(/-+/g)].map(m => [m.index, m.index + m[0].length]);
  // Each heading sits exactly above its dashes
  if (marks.some(([a, b]) => { const h = head.slice(a, b); return h.length !== b - a || h !== h.trim(); })) return null;
  // Text columns start at their dashes. Number columns end there and can start further left, but hold no spaces: so the
  // last place before the dashes that is empty in every line is where the column starts.
  const cuts = [0];
  for (let i = 1; i < marks.length; i++) {
    let c = marks[i][0] - 1;
    while (c >= marks[i - 1][1] && all.some(l => (l[c] || ' ') !== ' ')) c--;
    if (c < marks[i - 1][1]) return null;
    cuts.push(c);
  }
  const cells = l => cuts.map((c, i) => l.slice(c, cuts[i + 1]).trim());
  return { head: cells(head), rows: rows.map(cells) };
}

function rowCards({ head, rows }) {
  const box = el('div', 'cards');
  // The first column that is not just numbers names the row
  const isName = i => rows.some(r => /[^\d\s.,:%-]/.test(r[i]));
  const name = Math.max(0, head.findIndex((_, i) => isName(i)));
  const add = list => list.forEach(r => {
    const card = el('div', 'card');
    card.append(el('b', null, r[name] || '(none)'));
    const dl = el('dl');
    head.forEach((h, i) => { if (i !== name && r[i]) dl.append(el('dt', null, h), el('dd', null, r[i])); });
    if (dl.childElementCount) card.append(dl);
    box.append(card);
  });
  box.append(el('div', 'cards-head', `${head[name]} · ${rows.length.toLocaleString()} row${rows.length === 1 ? '' : 's'}`));
  add(rows.slice(0, CARDS_FIRST));
  if (rows.length > CARDS_FIRST) {
    const more = el('button', 'mini', `Show all ${rows.length.toLocaleString()} rows`);
    more.type = 'button';
    more.onclick = () => { more.remove(); add(rows.slice(CARDS_FIRST)); };
    box.append(more);
  }
  return box;
}

// Adds the output to its box, with a button in the heading that switches between cards and text (small screens only).
function showOutput(box, headLine, out) {
  const parts = outputParts(out);
  if (!parts.some(p => p.rows)) {
    // No table found. Other text may wrap on a small screen, but not if it still holds something like one.
    box.append(el('pre', /^ *-+ +-+/m.test(out) ? null : 'wrap', out));
    return;
  }
  const cards = el('div', 'as-cards');
  parts.forEach(p => cards.append(p.rows ? rowCards(p) : el('pre', 'wrap', p.text)));
  box.append(el('pre', 'as-text', out), cards);
  const swap = el('button', 'mini swap', 'Show as text');
  swap.type = 'button';
  swap.onclick = () => { swap.textContent = box.classList.toggle('text-only') ? 'Show as cards' : 'Show as text'; };
  headLine.append(swap);
}

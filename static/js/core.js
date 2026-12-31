// Shared by the other files: the page elements, the chat state, and small helpers.

const chat = document.getElementById('chat');
const scroller = document.getElementById('scroller');
const input = document.getElementById('input');
const sendBtn = document.getElementById('send');
const statusEl = document.getElementById('status');

// What the model sees. Assistant turns include the script and, once run, its output.
let phone = null;   // set when the page is served to a phone: { signed_in, user, https } (phone.js)
const history = [];
let busy = false;

function el(tag, cls, text) {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined) e.textContent = text;
  return e;
}
const onTouch = matchMedia('(hover: none) and (pointer: coarse)').matches;   // a phone or tablet: focusing a box opens its keyboard
function toBottom() { scroller.scrollTop = scroller.scrollHeight; }

async function api(method, url, body) {
  const res = await fetch(url, { method, headers: { 'Content-Type': 'application/json' }, body: body ? JSON.stringify(body) : undefined });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.detail || res.statusText);
  return data;
}

function fmtNum(v) {
  if (v === null || v === undefined) return '?';
  return v >= 100 ? Math.round(v).toLocaleString() : v.toLocaleString(undefined, { maximumFractionDigits: 1 });
}

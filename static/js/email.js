// ---- Email settings (Brevo). The key is write-only: the page never gets it back.
const schEmail = document.getElementById('schEmail');
let EMAIL = { configured: false, key_set: false, sender: '', sender_name: '' };
let emReturn = null;   // where Back goes: the list, or the wizard step that asked for email
async function loadEmail() { try { EMAIL = await api('GET', '/api/email'); } catch (e) { } return EMAIL; }
async function openEmail(back) {
  emReturn = back || null;
  await loadEmail();
  document.getElementById('emSender').value = EMAIL.sender || '';
  document.getElementById('emName').value = EMAIL.sender_name || '';
  const key = document.getElementById('emKey'); key.value = '';
  key.placeholder = EMAIL.key_set ? 'Saved (leave blank to keep it)' : 'xkeysib-…';
  document.getElementById('emStatus').textContent = EMAIL.configured ? 'Email is set up.' : 'Email is not set up yet.';
  document.getElementById('emError').hidden = true;
  schList.hidden = true; schWizard.hidden = true; schEmail.hidden = false;
}
function closeEmail() {
  schEmail.hidden = true;
  if (emReturn === 'settings') schDlg.close();
  else if (emReturn === 'wizard') { schWizard.hidden = false; showStep(); } else { schList.hidden = false; refreshSchedules(); }
}
async function saveEmail() {
  const err = document.getElementById('emError'); err.hidden = true;
  await api('POST', '/api/email', { sender: document.getElementById('emSender').value.trim(),
    sender_name: document.getElementById('emName').value.trim(), api_key: document.getElementById('emKey').value.trim() });
  document.getElementById('emKey').value = '';
  return loadEmail();
}
document.getElementById('schEmailBtn').onclick = () => openEmail();
document.getElementById('emBack').onclick = closeEmail;
schEmail.onsubmit = async ev => {
  ev.preventDefault();
  const err = document.getElementById('emError');
  try { await saveEmail(); closeEmail(); } catch (e) { err.textContent = String(e.message || e); err.hidden = false; }
};
document.getElementById('emTest').onclick = async () => {
  const b = document.getElementById('emTest'), err = document.getElementById('emError'), st = document.getElementById('emStatus');
  err.hidden = true; b.disabled = true; b.textContent = 'Sending…';
  try {
    await saveEmail();
    const r = await api('POST', '/api/email/test', { to: document.getElementById('emTestTo').value.trim() });
    st.textContent = `Test email sent to ${r.to}. Check the inbox (and the spam folder the first time).`;
  } catch (e) { err.textContent = String(e.message || e); err.hidden = false; }
  b.disabled = false; b.textContent = 'Send test';
};

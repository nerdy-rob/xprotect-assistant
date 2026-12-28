// Starts the page. Loaded last, once everything above exists.

async function init() {
  loadReports();
  if (location.hash === '#dashboard') showView(true);
  startGlance();
  const c = await loadStatus();
  renderRecent(c ? c.recent : []);
  if (c && c.recent && c.recent.length) prefill(c.recent[0]);
  if (!c || !c.connected) openConn();
}

renderEmpty();
init();

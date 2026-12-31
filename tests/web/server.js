// Serves static/ the way the app does (Program.cs): the page at /, its files under /static. XPA_STATIC picks another folder.
const http = require('http'), fs = require('fs'), path = require('path');

const root = path.resolve(process.env.XPA_STATIC || path.join(__dirname, '../../static'));
const TYPES = { '.html': 'text/html; charset=utf-8', '.css': 'text/css', '.js': 'text/javascript', '.json': 'application/json', '.svg': 'image/svg+xml', '.png': 'image/png', '.ico': 'image/x-icon' };

http.createServer((req, res) => {
  const name = decodeURIComponent(new URL(req.url, 'http://localhost').pathname);
  const file = name === '/' ? path.join(root, 'index.html') : name === '/favicon.ico' ? path.join(root, 'icon.ico')
    : name.startsWith('/static/') ? path.join(root, name.slice('/static/'.length)) : '';
  if (!file.startsWith(root + path.sep) || !fs.existsSync(file) || !fs.statSync(file).isFile()) { res.writeHead(404); res.end(); return; }
  res.writeHead(200, { 'Content-Type': TYPES[path.extname(file)] || 'application/octet-stream', 'Cache-Control': 'no-cache' });
  fs.createReadStream(file).pipe(res);
}).listen(8799, '127.0.0.1');

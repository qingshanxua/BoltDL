// 测试用静态文件服务器：支持 Range / HEAD / Content-Length，用于验证分段引擎。
// 用法: node range-server.js <file> [port] [--no-range]
const http = require('http');
const fs = require('fs');
const path = require('path');

const file = process.argv[2];
const port = Number(process.argv[3] || 18080);
const disableRange = process.argv.includes('--no-range');
if (!file) { console.error('usage: node range-server.js <file> [port] [--no-range]'); process.exit(2); }

const stat = fs.statSync(file);
const total = stat.size;

const server = http.createServer((req, res) => {
  const range = req.headers.range;
  const common = {
    'Accept-Ranges': disableRange ? 'none' : 'bytes',
    'Content-Type': 'application/octet-stream',
    'ETag': '"' + total + '-' + stat.mtimeMs + '"',
    'Last-Modified': stat.mtime.toUTCString(),
  };

  if (req.method === 'HEAD') {
    res.writeHead(200, { ...common, 'Content-Length': total });
    return res.end();
  }

  if (!disableRange && range) {
    const m = /^bytes=(\d+)-(\d*)$/.exec(range.trim());
    if (!m) { res.writeHead(416, common); return res.end(); }
    const start = Number(m[1]);
    const end = m[2] === '' ? total - 1 : Math.min(Number(m[2]), total - 1);
    if (start > end || start >= total) { res.writeHead(416, common); return res.end(); }
    res.writeHead(206, {
      ...common,
      'Content-Length': end - start + 1,
      'Content-Range': `bytes ${start}-${end}/${total}`,
    });
    fs.createReadStream(file, { start, end }).pipe(res);
    return;
  }

  res.writeHead(200, { ...common, 'Content-Length': total });
  fs.createReadStream(file).pipe(res);
});

server.listen(port, '127.0.0.1', () => {
  console.log(`serving ${path.basename(file)} (${total} B) on http://127.0.0.1:${port}/${path.basename(file)}` +
              (disableRange ? '  [Range disabled]' : ''));
});

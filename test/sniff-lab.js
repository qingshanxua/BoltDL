// 嗅探测试站：同时提供 HTML 页面、可下载二进制、HLS 清单，
// 用来验证 content.js 的 DOM 扫描与 webRequest 的响应头观察。
const http = require('http');
const fs = require('fs');
const path = require('path');

const port = Number(process.argv[2] || 18090);
const mediaFile = process.argv[3];      // 用来当 mp4 的大文件
const stat = mediaFile && fs.existsSync(mediaFile) ? fs.statSync(mediaFile) : null;

const page = `<!doctype html>
<meta charset="utf-8"><title>sniff lab</title>
<h1>sniff lab</h1>
<p>页面里放了四种可下载目标，用来测试扩展的嗅探能力。</p>

<video src="/videos/demo.mp4" controls width="320"></video>

<ul>
  <li><a href="/files/report.pdf">年度报告 PDF</a></li>
  <li><a href="/files/archive.zip">归档 ZIP</a></li>
  <li><a href="/videos/movie.mkv">电影 MKV</a></li>
  <li><a href="/normal.html">普通页面（不该被抓）</a></li>
</ul>

<script>
  // 播放器常见写法：清单地址裸挂在脚本里，靠正则兜底
  window.videoUrl = "/stream/hls/master.m3u8";

  // 主动请求一个 HLS 分片，验证扩展会把它识别为分片并忽略（不是候选）
  setTimeout(() => {
    fetch('/videos/seg/0001.m4s').then(r => r.arrayBuffer()).catch(() => {});
    fetch('/videos/seg/0002.m4s').then(r => r.arrayBuffer()).catch(() => {});
  }, 300);
</script>
`;

const server = http.createServer((req, res) => {
  const url = req.url.split('?')[0];

  if (url === '/' || url === '/normal.html') {
    const body = url === '/' ? page : '<!doctype html><title>normal</title><p>just a page</p>';
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Content-Length': Buffer.byteLength(body) });
    return res.end(body);
  }

  // 真实场景页：用 hls.js（X 等站点同样的加载方式）播放一个远程真流。
  // 用来验证扩展在"播放器用 XHR 拉清单"的情况下能不能嗅到 m3u8。
  if (url === '/real-hls') {
    const body = `<!doctype html>
<meta charset="utf-8"><title>real hls lab</title>
<h1>real hls lab</h1>
<p>hls.js + 远程真实流，播放器通过 XHR 拉 m3u8。</p>
<video id="v" controls muted width="480"></video>
<script src="https://cdn.jsdelivr.net/npm/hls.js@1.5.17/dist/hls.min.js"><\/script>
<script>
  var v = document.getElementById('v');
  var src = 'https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8';
  v.muted = true;
  if (window.Hls && Hls.isSupported()) {
    var hls = new Hls({ startLevel: -1 });
    hls.loadSource(src);
    hls.attachMedia(v);
    hls.on(Hls.Events.MANIFEST_PARSED, function () { v.play().catch(function(){}); });
  } else {
    v.src = src;
  }
<\/script>
`;
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Content-Length': Buffer.byteLength(body) });
    return res.end(body);
  }

  if (url === '/stream/hls/master.m3u8') {
    const body = [
      '#EXTM3U',
      '#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=854x480',
      '480p/index.m3u8',
      '#EXT-X-STREAM-INF:BANDWIDTH=2500000,RESOLUTION=1280x720',
      '720p/index.m3u8',
      '',
    ].join('\n');
    res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl', 'Content-Length': Buffer.byteLength(body) });
    return res.end(body);
  }

  // 子清单：480p 两片，720p 三片
  const variant = /^\/stream\/hls\/(480p|720p)\/index\.m3u8$/.exec(url);
  if (variant) {
    const n = variant[1] === '720p' ? 3 : 2;
    const lines = ['#EXTM3U', '#EXT-X-VERSION:3', '#EXT-X-TARGETDURATION:4'];
    for (let i = 0; i < n; i++) lines.push('#EXTINF:4.0,', `seg${i}.ts`);
    lines.push('#EXT-X-ENDLIST', '');
    const body = lines.join('\n');
    res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl', 'Content-Length': Buffer.byteLength(body) });
    return res.end(body);
  }

  // 加密流：用来验证引擎会明确拒绝，而不是产出一个坏文件
  if (url === '/stream/hls/enc.m3u8') {
    const body = [
      '#EXTM3U',
      '#EXT-X-VERSION:3',
      '#EXT-X-TARGETDURATION:4',
      '#EXT-X-KEY:METHOD=AES-128,URI="key.bin"',
      '#EXTINF:4.0,',
      'seg0.ts',
      '#EXT-X-ENDLIST',
      '',
    ].join('\n');
    res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl', 'Content-Length': Buffer.byteLength(body) });
    return res.end(body);
  }

  // 分片：每片 256KB，内容按序号填充，便于校验拼接顺序
  const seg = /^\/stream\/hls\/(480p|720p)\/seg(\d+)\.ts$/.exec(url);
  if (seg) {
    const fill = Number(seg[2]) & 0xff;
    const body = Buffer.alloc(256 * 1024, fill);
    res.writeHead(200, { 'Content-Type': 'video/mp2t', 'Content-Length': body.length });
    return res.end(body);
  }

  // 媒体/压缩包：有 Range 用 Range，没有就整发
  const isMedia = /^\/videos\/|^\/files\//.test(url);
  if (isMedia) {
    const type =
      url.endsWith('.mp4') ? 'video/mp4' :
      url.endsWith('.mkv') ? 'video/x-matroska' :
      url.endsWith('.pdf') ? 'application/pdf' :
      url.endsWith('.zip') ? 'application/zip' : 'application/octet-stream';

    if (stat) {
      const range = req.headers.range;
      const common = { 'Content-Type': type, 'Accept-Ranges': 'bytes' };
      if (range) {
        const m = /^bytes=(\d+)-(\d*)$/.exec(range.trim());
        const start = Number(m[1]);
        const end = m[2] === '' ? stat.size - 1 : Math.min(Number(m[2]), stat.size - 1);
        res.writeHead(206, {
          ...common,
          'Content-Length': end - start + 1,
          'Content-Range': `bytes ${start}-${end}/${stat.size}`,
        });
        return fs.createReadStream(mediaFile, { start, end }).pipe(res);
      }
      res.writeHead(200, { ...common, 'Content-Length': stat.size });
      return fs.createReadStream(mediaFile).pipe(res);
    }

    const body = Buffer.alloc(1024 * 1024, 0x41); // 1MB 占位
    res.writeHead(200, { 'Content-Type': type, 'Content-Length': body.length, 'Accept-Ranges': 'bytes' });
    return res.end(body);
  }

  res.writeHead(404, { 'Content-Type': 'text/plain' });
  res.end('not found');
});

server.listen(port, '127.0.0.1', () => {
  console.log(`sniff lab on http://127.0.0.1:${port}/  media=${mediaFile || '(1MB placeholder)'}`);
});

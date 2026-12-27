// 引擎回归测试：用一组"刁难型"本地服务器覆盖下载引擎的各条路径与异常分支。
//
// 用法: node engine-test.js [boltdl.exe 或 boltdl.dll]
//   默认依次尝试 ../publish/boltdl.exe、../bin/Release/net9.0/boltdl.dll
//
// 覆盖：分段 / 重定向 / 服务端忽略 Range / 卡死超时 / Content-Range 错位 /
//       chunked / 截断检测 / connect 被拒 / IPv6 / HTTPS 分段 / HTTPS 单流 /
//       证书校验 / 续传丢文件 / 限速 / HLS 重定向 + 合并 / HLS 限速 / BYTERANGE 拒绝
// 只依赖 Node 内置模块；HTTPS 自签证书由 PowerShell 生成（New-SelfSignedCertificate）。

const http = require('http');
const https = require('https');
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const { spawn, spawnSync } = require('child_process');

const ROOT = path.resolve(__dirname, '..');
const WORK = path.join(__dirname, '_engine');
const PORT = 18201, PORT_DIE = 18202, PORT_V6 = 18203, PORT_TLS = 18204;

// ───────────── 被测程序 ─────────────
const target = path.resolve(process.argv[2]
  || [path.join(ROOT, 'publish', 'boltdl.exe'), path.join(ROOT, 'bin', 'Release', 'net9.0', 'boltdl.dll')]
       .find((p) => fs.existsSync(p)) || '');
if (!target || !fs.existsSync(target)) { console.error('找不到 boltdl'); process.exit(2); }
const viaDll = target.toLowerCase().endsWith('.dll');
const DOTNET = 'C:\\Program Files\\dotnet\\dotnet.exe';
const cmdOf = (args) => (viaDll ? [DOTNET, [target, ...args]] : [target, args]);

// 必须异步：服务器跑在本进程，spawnSync 会把事件循环卡死
function run(args, timeoutMs = 60000) {
  const [exe, a] = cmdOf(args);
  const t0 = Date.now();
  return new Promise((resolve) => {
    const child = spawn(exe, a, { cwd: WORK, windowsHide: true });
    const chunks = [];
    child.stdout.on('data', (d) => chunks.push(d));
    child.stderr.on('data', (d) => chunks.push(d));
    let timedOut = false;
    const timer = setTimeout(() => { timedOut = true; spawnSync('taskkill', ['/PID', String(child.pid), '/T', '/F']); }, timeoutMs);
    child.on('close', (code) => {
      clearTimeout(timer);
      // 重定向时 .NET 按控制台代码页（中文系统为 936）输出：UTF-8 解不开就按 GBK 解
      const buf = Buffer.concat(chunks);
      let out = buf.toString('utf8');
      if (out.includes('\uFFFD')) { try { out = new TextDecoder('gbk').decode(buf); } catch { } }
      resolve({ code, timedOut, out, ms: Date.now() - t0 });
    });
  });
}

// ───────────── 夹具 ─────────────
fs.rmSync(WORK, { recursive: true, force: true });
fs.mkdirSync(WORK, { recursive: true });

const DATA = crypto.randomBytes(6 * 1024 * 1024);
const sha = (b) => crypto.createHash('sha256').update(b).digest('hex');
const DATA_SHA = sha(DATA);
const SEGS = [0, 1, 2].map((i) => Buffer.alloc(256 * 1024, 0x41 + i));   // 每片内容不同，拼错顺序可被发现
const HLS_ALL = Buffer.concat(SEGS);

let stallOnce = true;
let badRangeOnce = true;

function serveRange(req, res, { advertise = true, honor = true } = {}) {
  const total = DATA.length;
  const common = {
    'Content-Type': 'application/octet-stream',
    'Accept-Ranges': advertise ? 'bytes' : 'none',
    ETag: '"fixture-1"',
  };
  if (req.method === 'HEAD') { res.writeHead(200, { ...common, 'Content-Length': total }); return res.end(); }
  const m = honor && /^bytes=(\d+)-(\d*)$/.exec(req.headers.range || '');
  if (m) {
    const s = +m[1], e = m[2] === '' ? total - 1 : Math.min(+m[2], total - 1);
    res.writeHead(206, { ...common, 'Content-Length': e - s + 1, 'Content-Range': `bytes ${s}-${e}/${total}` });
    return res.end(DATA.subarray(s, e + 1));
  }
  res.writeHead(200, { ...common, 'Content-Length': total });
  res.end(DATA);
}

function handler(req, res) {
  const u = new URL(req.url, 'http://x');
  const p = u.pathname;
  const range = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range || '');

  if (p === '/file.bin') return serveRange(req, res);
  if (p === '/norange.bin') return serveRange(req, res, { advertise: false, honor: false });
  if (p === '/ignore-range.bin') return serveRange(req, res, { advertise: true, honor: false });
  if (p === '/redir2') { res.writeHead(301, { Location: 'redir' }); return res.end(); }        // 相对 Location
  if (p === '/redir') { res.writeHead(302, { Location: '/file.bin' }); return res.end(); }

  if (p === '/stall.bin') {
    // 第一个非零起点的段：发出头和 64 KB 后永远挂住
    if (req.method === 'GET' && range && +range[1] > 0 && stallOnce) {
      stallOnce = false;
      const s = +range[1], e = Math.min(+range[2], DATA.length - 1);
      res.writeHead(206, { 'Content-Length': e - s + 1, 'Content-Range': `bytes ${s}-${e}/${DATA.length}` });
      res.write(DATA.subarray(s, s + 65536));
      return;   // 不 end
    }
    return serveRange(req, res);
  }

  if (p === '/badrange.bin') {
    // 第一个非零起点的段：Content-Range 起点错位 1000 字节（旧实现会"校正"出空洞）
    if (req.method === 'GET' && range && +range[1] > 0 && badRangeOnce) {
      badRangeOnce = false;
      const s = +range[1] + 1000, e = Math.min(+range[2], DATA.length - 1);
      res.writeHead(206, { 'Content-Length': e - s + 1, 'Content-Range': `bytes ${s}-${e}/${DATA.length}` });
      return res.end(DATA.subarray(s, e + 1));
    }
    return serveRange(req, res);
  }

  if (p === '/chunked.bin') {
    if (req.method === 'HEAD') { res.writeHead(200, { 'Content-Type': 'application/octet-stream' }); return res.end(); }
    res.writeHead(200, { 'Content-Type': 'application/octet-stream', 'Transfer-Encoding': 'chunked' });
    let off = 0;
    const pump = () => {
      while (off < DATA.length) {
        const n = Math.min(100000, DATA.length - off);
        const ok = res.write(DATA.subarray(off, off + n));
        off += n;
        if (!ok) return res.once('drain', pump);
      }
      res.end();
    };
    return pump();
  }

  if (p === '/truncated.bin') {
    if (req.method === 'HEAD') { res.writeHead(200, { 'Content-Length': DATA.length, 'Accept-Ranges': 'none' }); return res.end(); }
    res.writeHead(200, { 'Content-Length': DATA.length, 'Accept-Ranges': 'none' });
    res.write(DATA.subarray(0, DATA.length / 2), () => res.socket.destroy());
    return;
  }

  // ── HLS ──
  if (p === '/hls/master.m3u8') { res.writeHead(302, { Location: '/hls/real/master.m3u8' }); return res.end(); }
  if (p === '/hls/real/master.m3u8') {
    res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl' });
    return res.end('#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=100000\nlow/index.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=900000\nv1/index.m3u8\n');
  }
  if (p === '/hls/real/v1/index.m3u8') {
    res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl' });
    return res.end('#EXTM3U\n#EXT-X-TARGETDURATION:4\n' +
      SEGS.map((_, i) => `#EXTINF:4.0,\nseg${i}.ts\n`).join('') + '#EXT-X-ENDLIST\n');
  }
  const seg = /^\/hls\/real\/v1\/seg(\d)\.ts$/.exec(p);
  if (seg) { res.writeHead(200, { 'Content-Type': 'video/mp2t', 'Content-Length': SEGS[+seg[1]].length }); return res.end(SEGS[+seg[1]]); }
  if (p === '/hls/real/low/index.m3u8') { res.writeHead(500); return res.end('不该选到低码率'); }
  if (p === '/hls/br.m3u8') {
    res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl' });
    return res.end('#EXTM3U\n#EXTINF:4.0,\n#EXT-X-BYTERANGE:1000@0\nall.ts\n#EXT-X-ENDLIST\n');
  }

  res.writeHead(404); res.end();
}

// 只应答一次 HEAD 就关门的服务器：之后所有 connect 都会被拒
function startDying() {
  const sockets = new Set();
  const srv = http.createServer((req, res) => {
    res.writeHead(200, { 'Content-Length': DATA.length, 'Accept-Ranges': 'bytes' });
    res.end();
    res.on('finish', () => { srv.close(); for (const s of sockets) s.destroy(); });
  });
  srv.on('connection', (s) => { sockets.add(s); s.on('close', () => sockets.delete(s)); });
  return new Promise((ok) => srv.listen(PORT_DIE, '127.0.0.1', () => ok(srv)));
}

function ensurePfx() {
  const pfx = path.join(WORK, 'cert.pfx');
  // 直接用 .NET API 生成（不依赖 PKI 模块 / Cert: 驱动器，受限会话里它们可能加载不了），不进证书存储
  const ps = `
    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    $req = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest('CN=localhost', $rsa,
      [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = New-Object System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder
    $san.AddDnsName('localhost')
    $req.CertificateExtensions.Add($san.Build())
    $c = $req.CreateSelfSigned([DateTimeOffset]::Now.AddDays(-1), [DateTimeOffset]::Now.AddDays(2))
    [IO.File]::WriteAllBytes('${pfx}', $c.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, 'idmtest'))`;
  spawnSync('powershell', ['-NoProfile', '-NonInteractive', '-Command', ps], { encoding: 'utf8' });
  return fs.existsSync(pfx) ? fs.readFileSync(pfx) : null;
}

// ───────────── 断言 ─────────────
let pass = 0, fail = 0;
const ok = (m) => { pass++; console.log('  [PASS] ' + m); };
const bad = (m, r) => { fail++; console.log('  [FAIL] ' + m + (r ? `\n         exit=${r.code} timedOut=${!!r.timedOut} ${r.ms}ms\n         ${r.out.trim().split('\n').slice(-3).join('\n         ')}` : '')); };
const fileSha = (f) => (fs.existsSync(f) ? sha(fs.readFileSync(f)) : null);

async function expectSha(name, args, file, wantSha, extra = () => true) {
  const out = path.join(WORK, file);
  fs.rmSync(out, { force: true });
  const r = await run([...args, '-o', out, '--quiet']);
  if (r.code === 0 && fileSha(out) === wantSha && extra(r)) ok(`${name}（${r.ms} ms）`);
  else bad(name, r);
  return r;
}

async function expectFail(name, args, file, maxMs, msgRe) {
  const out = path.join(WORK, file);
  fs.rmSync(out, { force: true });
  const r = await run([...args, '-o', out, '--quiet'], maxMs + 10000);
  const msgOk = !msgRe || msgRe.test(r.out);
  if (r.code !== 0 && !r.timedOut && r.ms <= maxMs && msgOk && !/完成:/.test(r.out)) ok(`${name}（${r.ms} ms 内失败退出）`);
  else bad(name, r);
  return r;
}

// ───────────── 主流程 ─────────────
(async () => {
  console.log(`被测: ${target}\n`);
  const srv = http.createServer(handler);
  await new Promise((r) => srv.listen(PORT, '127.0.0.1', r));
  const v6 = http.createServer(handler);
  const v6ok = await new Promise((r) => { v6.once('error', () => r(false)); v6.listen(PORT_V6, '::1', () => r(true)); });
  const pfx = ensurePfx();
  let tls = null;
  if (pfx) {
    tls = https.createServer({ pfx, passphrase: 'idmtest' }, handler);
    await new Promise((r) => tls.listen(PORT_TLS, '127.0.0.1', r));
  }

  const H = `http://127.0.0.1:${PORT}`;
  const S = `https://localhost:${PORT_TLS}`;

  try {
    console.log('== HTTP 分段 ==');
    await expectSha('8 段分段下载', [`${H}/file.bin`], 'a.bin', DATA_SHA);
    await expectSha('16 段分段下载', [`${H}/file.bin`, '-c', '16'], 'b.bin', DATA_SHA);
    await expectSha('重定向 301(相对)→302→文件', [`${H}/redir2`], 'redir.bin', DATA_SHA);
    await expectSha('服务端声明 Range 却回 200 → 自动退单流', [`${H}/ignore-range.bin`], 'ign.bin', DATA_SHA);
    await expectSha('段卡死 → 超时重试', [`${H}/stall.bin`, '--timeout', '1500'], 'stall.bin', DATA_SHA,
      (r) => r.ms < 30000);
    await expectSha('Content-Range 错位 → 判失败重试（不留空洞）', [`${H}/badrange.bin`], 'badr.bin', DATA_SHA);
    await expectSha('限速 2 MB/s（6 MB ≥ 2.5 s）', [`${H}/file.bin`, '-l', '2048'], 'lim.bin', DATA_SHA,
      (r) => r.ms >= 2500);

    console.log('\n== 单流 ==');
    await expectSha('不支持 Range → 单流', [`${H}/norange.bin`], 'nr.bin', DATA_SHA);
    await expectSha('chunked 无长度 → 解码', [`${H}/chunked.bin`], 'ch.bin', DATA_SHA);
    await expectFail('截断响应 → 报错而非假成功', [`${H}/truncated.bin`, '--timeout', '3000'], 'tr.bin', 20000, /中断|失败/);

    console.log('\n== 连接异常 ==');
    await startDying();
    await expectFail('探测后服务器下线 → connect 被拒不挂死', [`http://127.0.0.1:${PORT_DIE}/x.bin`, '--retries', '2', '--timeout', '3000'],
      'die.bin', 20000, /未完成/);
    await expectFail('无人监听的端口 → 探测失败并给出原因', [`http://127.0.0.1:1/x.bin`, '--timeout', '2000'], 'none.bin', 20000, /无法探测/);

    console.log('\n== IPv6 ==');
    if (v6ok) {
      await expectSha('http://[::1] 字面量', [`http://[::1]:${PORT_V6}/file.bin`], 'v6a.bin', DATA_SHA);
      await expectSha('localhost（服务只监听 ::1，需地址回退）', [`http://localhost:${PORT_V6}/file.bin`], 'v6b.bin', DATA_SHA);
    } else console.log('  [SKIP] 本机不支持 ::1');

    console.log('\n== HTTPS ==');
    if (tls) {
      await expectSha('HTTPS 分段（--insecure）', [`${S}/file.bin`, '--insecure'], 's1.bin', DATA_SHA);
      await expectSha('HTTPS 不支持 Range → TLS 单流', [`${S}/norange.bin`, '--insecure'], 's2.bin', DATA_SHA);
      await expectSha('HTTPS 声明 Range 却回 200 → 退单流', [`${S}/ignore-range.bin`, '--insecure'], 's3.bin', DATA_SHA);
      await expectFail('自签证书默认被拒（证书校验生效）', [`${S}/file.bin`, '--timeout', '3000'], 's4.bin', 20000, /无法探测/);
    } else console.log('  [SKIP] 无法生成自签证书');

    console.log('\n== 续传 ==');
    {
      const out = path.join(WORK, 'resume.bin');
      fs.rmSync(out, { force: true }); fs.rmSync(out + '.boltdlstate', { force: true });
      // 先限速跑一会儿再强杀，留下状态文件
      const [exe, a] = cmdOf([`${H}/file.bin`, '-o', out, '-l', '1024', '--quiet']);
      const child = spawn(exe, a, { cwd: WORK, windowsHide: true });
      await new Promise((r) => setTimeout(r, 2500));
      spawnSync('taskkill', ['/PID', String(child.pid), '/T', '/F']);
      await new Promise((r) => setTimeout(r, 500));
      const hadState = fs.existsSync(out + '.boltdlstate');

      // 正常续传
      const r1 = await run([`${H}/file.bin`, '-o', out, '--quiet']);
      if (hadState && r1.code === 0 && fileSha(out) === DATA_SHA) ok(`强杀后续传 SHA 一致（${r1.ms} ms）`);
      else bad(`强杀后续传（state=${hadState}）`, r1);

      // 状态文件还在、输出文件却没了 → 必须重新下载而不是产出全 0 空洞
      const child2 = spawn(...cmdOf([`${H}/file.bin`, '-o', out, '--no-resume', '-l', '1024', '--quiet']), { cwd: WORK, windowsHide: true });
      await new Promise((r) => setTimeout(r, 2500));
      spawnSync('taskkill', ['/PID', String(child2.pid), '/T', '/F']);
      await new Promise((r) => setTimeout(r, 500));
      const hadState2 = fs.existsSync(out + '.boltdlstate');
      fs.rmSync(out, { force: true });
      const r2 = await run([`${H}/file.bin`, '-o', out, '--quiet']);
      if (hadState2 && r2.code === 0 && fileSha(out) === DATA_SHA) ok('状态在、文件丢 → 重新规划，SHA 一致');
      else bad(`状态在、文件丢（state=${hadState2}）`, r2);
    }

    console.log('\n== HLS ==');
    await expectSha('master 重定向 → 选最高码率 → 相对分片 → 顺序合并', [`${H}/hls/master.m3u8`], 'h1.ts', sha(HLS_ALL));
    await expectSha('HLS 并发 8 路限速 256 KB/s（768 KB ≥ 2.3 s）', [`${H}/hls/master.m3u8`, '-l', '256'], 'h2.ts', sha(HLS_ALL),
      (r) => r.ms >= 2300);
    {
      const out = path.join(WORK, 'br.ts');
      const r = await run([`${H}/hls/br.m3u8`, '-o', out, '--quiet']);
      if (r.code !== 0 && /BYTERANGE/.test(r.out) && !fs.existsSync(out)) ok('EXT-X-BYTERANGE 明确拒绝，未产出文件');
      else bad('EXT-X-BYTERANGE 拒绝', r);
    }

    console.log('\n== CLI ==');
    {
      const r = await run(['--help']);
      if (r.code === 0 && /--insecure/.test(r.out) && /--hls-variant/.test(r.out)) ok('--help 列出全部选项');
      else bad('--help', r);
    }
  } finally {
    srv.close(); v6.close(); if (tls) tls.close();
  }

  console.log(`\n结果: ${pass} 通过, ${fail} 失败`);
  if (fail === 0) fs.rmSync(WORK, { recursive: true, force: true });
  process.exit(fail ? 1 : 0);
})();

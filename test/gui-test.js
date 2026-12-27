// 界面集成测试：启动一个隔离的界面实例（BOLTDL_INSTANCE / BOLTDL_DATA），
// 经命名管道驱动它，并用 UI Automation 点击真实按钮，验证 BoltDL 式流程端到端可用。
//
// 用法: node gui-test.js [boltdl.exe]
//
// 覆盖：直接投递 → 进度窗口 → 下载完成窗口 → SHA；暂停 → 续传状态落盘 → 继续 → SHA；
//       「下载文件信息」窗口 → UIA 点击「开始下载」→ SHA；第二个实例转交前台；
//       浏览器宿主（--native-host 帧协议）→ 界面；删除任务连同文件；退出。

const http = require('http');
const net = require('net');
const fs = require('fs');
const os = require('os');
const path = require('path');
const crypto = require('crypto');
const { spawn, spawnSync } = require('child_process');

const ROOT = path.resolve(__dirname, '..');
const exe = path.resolve(process.argv[2] || path.join(ROOT, 'publish', 'boltdl.exe'));
const INSTANCE = 'guitest' + process.pid;
const PIPE = '\\\\.\\pipe\\BoltDL.Pipe.' + INSTANCE;
const WORK = path.join(os.tmpdir(), 'boltdl-guitest-' + process.pid);
const DL = path.join(WORK, 'dl');
const PORT = 18301;
const env = { ...process.env, BOLTDL_INSTANCE: INSTANCE, BOLTDL_DATA: path.join(WORK, 'data') };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

fs.mkdirSync(DL, { recursive: true });
const DATA = crypto.randomBytes(20 * 1024 * 1024);
const sha = (b) => crypto.createHash('sha256').update(b).digest('hex');
const DATA_SHA = sha(DATA);
const fileSha = (f) => (fs.existsSync(f) ? sha(fs.readFileSync(f)) : null);

// 支持 Range + 鉴权附件模拟（类 QQ 邮箱）的文件服务器
const server = http.createServer((req, res) => {
  const u = new URL(req.url, `http://127.0.0.1:${PORT}`);
  if (u.pathname === '/attach/download') {
    const okCookie = (req.headers.cookie || '').includes('qm_sk=secret123');
    const okUa = req.headers['user-agent'] === 'ChromeTestUA/130';
    if (!okCookie || !okUa) {
      const err = Buffer.from('{"head":{"ret":-20002,"msg":"登录态失效，请重新登录。"}}', 'utf8');
      res.writeHead(200, { 'Content-Type': 'application/json', 'Content-Length': err.length });
      return res.end(req.method === 'HEAD' ? undefined : err);
    }
    const mode = u.searchParams.get('mode') || 'rfc5987';
    const hdr = { 'Accept-Ranges': 'bytes', 'Content-Type': 'application/pdf', 'Content-Length': DATA.length };
    if (mode === 'rfc5987') {
      hdr['Content-Disposition'] = "attachment; filename=\"fallback.pdf\"; filename*=UTF-8''%E5%8F%91%E7%A5%A8%E9%99%84%E4%BB%B6.pdf";
    } else if (mode === 'rfc2047') {
      hdr['Content-Disposition'] = 'attachment; filename="=?UTF-8?B?5oql6ZSA5Y2V5LiL6L29LnBkZg==?="';
    }
    if (req.method === 'HEAD') { res.writeHead(200, hdr); return res.end(); }
    const m = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range || '');
    if (m) {
      const s = +m[1], e = m[2] === '' ? DATA.length - 1 : Math.min(+m[2], DATA.length - 1);
      res.writeHead(206, { ...hdr, 'Content-Length': e - s + 1, 'Content-Range': `bytes ${s}-${e}/${DATA.length}` });
      return res.end(DATA.subarray(s, e + 1));
    }
    res.writeHead(200, hdr);
    return res.end(DATA);
  }

  const total = DATA.length;
  const h = { 'Accept-Ranges': 'bytes', 'Content-Type': 'application/octet-stream', ETag: '"g1"' };
  if (req.method === 'HEAD') { res.writeHead(200, { ...h, 'Content-Length': total }); return res.end(); }
  const m = /^bytes=(\d+)-(\d*)$/.exec(req.headers.range || '');
  if (m) {
    const s = +m[1], e = m[2] === '' ? total - 1 : Math.min(+m[2], total - 1);
    res.writeHead(206, { ...h, 'Content-Length': e - s + 1, 'Content-Range': `bytes ${s}-${e}/${total}` });
    return res.end(DATA.subarray(s, e + 1));
  }
  res.writeHead(200, { ...h, 'Content-Length': total });
  res.end(DATA);
});
const URL_ = (name) => `http://127.0.0.1:${PORT}/${name}`;

function pipe(obj, timeout = 5000) {
  return new Promise((resolve) => {
    const c = net.connect(PIPE);
    let buf = '';
    const t = setTimeout(() => { c.destroy(); resolve(null); }, timeout);
    c.on('connect', () => c.write(JSON.stringify(obj) + '\n'));
    c.on('data', (d) => {
      buf += d;
      const i = buf.indexOf('\n');
      if (i >= 0) { clearTimeout(t); c.end(); try { resolve(JSON.parse(buf.slice(0, i))); } catch { resolve(null); } }
    });
    c.on('error', () => { clearTimeout(t); resolve(null); });
  });
}

async function waitFor(pred, ms = 30000, step = 200) {
  const end = Date.now() + ms;
  while (Date.now() < end) { const v = await pred(); if (v) return v; await sleep(step); }
  return null;
}
const list = async () => (await pipe({ action: 'list' })) || { items: [], forms: [] };
const item = async (id) => (await list()).items.find((i) => i.id === id);

let pass = 0, fail = 0;
const ok = (m) => { pass++; console.log('  [PASS] ' + m); };
const bad = (m) => { fail++; console.log('  [FAIL] ' + m); };
const check = (cond, m, extra = '') => (cond ? ok(m) : bad(m + (extra ? ' — ' + extra : '')));

// 用 UI Automation 点击窗口里的按钮（与真人点击走同一条消息路径）
function uiaClick(windowName, buttonName) {
  const ps = `
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $A = [System.Windows.Automation.AutomationElement]
    $C = [System.Windows.Automation.PropertyCondition]
    $w = $null
    for ($i = 0; $i -lt 50 -and -not $w; $i++) {
      $w = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object $C($A::NameProperty, '${windowName}')))
      if (-not $w) { Start-Sleep -Milliseconds 100 }
    }
    if (-not $w) { 'NO_WINDOW'; exit 1 }
    $b = $w.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object $C($A::NameProperty, '${buttonName}')))
    if (-not $b) { 'NO_BUTTON'; exit 1 }
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    'CLICKED'`;
  const r = spawnSync('powershell', ['-NoProfile', '-NonInteractive', '-Command', ps], { encoding: 'utf8' });
  return (r.stdout || '') + (r.stderr || '');
}

(async () => {
  if (!fs.existsSync(exe)) { console.error('找不到 ' + exe); process.exit(2); }
  console.log(`被测: ${exe}\n实例: ${INSTANCE}\n`);
  await new Promise((r) => server.listen(PORT, '127.0.0.1', r));

  const gui = spawn(exe, ['--background'], { env, windowsHide: false, stdio: 'ignore' });
  let guiExited = false;
  gui.on('exit', () => (guiExited = true));

  try {
    console.log('== 启动 ==');
    const up = await waitFor(() => pipe({ action: 'list' }, 500), 15000);
    check(!!up, '界面以 --background 启动，管道就绪');
    check(up && !up.forms.includes('BoltDL'), '--background 不弹主窗口（只进托盘）', JSON.stringify(up && up.forms));

    console.log('\n== 直接投递（confirm=false）==');
    {
      const r = await pipe({ action: 'add', url: URL_('a.bin'), dir: DL, filename: 'a.bin', confirm: false, limitKBps: 8192 });
      check(r && r.ok && r.id, '投递成功', JSON.stringify(r));
      const sawProgress = await waitFor(async () => (await list()).forms.some((f) => /^\d+% a\.bin$/.test(f)), 8000, 100);
      check(!!sawProgress, '弹出下载进度窗口（标题「xx% a.bin」）');
      const done = await waitFor(async () => (await item(r.id))?.status === 'Complete', 30000);
      check(!!done, '下载完成');
      check(fileSha(path.join(DL, 'a.bin')) === DATA_SHA, 'SHA 与源一致');
      const sawDone = await waitFor(async () => (await list()).forms.includes('下载完成'), 5000);
      check(!!sawDone, '弹出「下载完成」窗口');
    }

    console.log('\n== 暂停 / 继续 ==');
    {
      const r = await pipe({ action: 'add', url: URL_('b.bin'), dir: DL, filename: 'b.bin', confirm: false, showWindow: false, limitKBps: 2048 });
      await sleep(2500);
      await pipe({ action: 'pause', id: r.id });
      const paused = await waitFor(async () => { const i = await item(r.id); return i?.status === 'Paused' ? i : null; }, 8000);
      check(paused && paused.received > 0 && paused.received < DATA.length, `暂停生效（已下载 ${paused && paused.received} B）`);
      check(fs.existsSync(path.join(DL, 'b.bin.boltdlstate')), '续传状态已落盘');
      // 继续时把限速去掉：resume 走与界面「继续」按钮相同的路径
      await pipe({ action: 'resume', id: r.id });
      const done = await waitFor(async () => (await item(r.id))?.status === 'Complete', 30000);
      check(!!done, '继续后完成');
      check(fileSha(path.join(DL, 'b.bin')) === DATA_SHA, '暂停→继续后 SHA 一致');
    }

    console.log('\n== 原版流程：下载文件信息窗口 → 点击「开始下载」==');
    {
      const r = await pipe({ action: 'add', url: URL_('c.bin'), dir: DL, filename: 'c.bin', showWindow: false });
      check(r && r.pending, '投递后等待用户确认', JSON.stringify(r));
      const shown = await waitFor(async () => (await list()).forms.includes('下载文件信息'), 8000);
      check(!!shown, '弹出「下载文件信息」窗口');
      const click = uiaClick('下载文件信息', '开始下载(S)');
      check(/CLICKED/.test(click), 'UI Automation 点击「开始下载(S)」', click.trim());
      const it = await waitFor(async () => (await list()).items.find((i) => i.file === 'c.bin' && i.status === 'Complete'), 30000);
      check(!!it, '点击后开始并完成下载');
      check(fileSha(path.join(DL, 'c.bin')) === DATA_SHA, 'SHA 一致');
    }

    console.log('\n== 单实例 ==');
    {
      const t0 = Date.now();
      const second = spawnSync(exe, [], { env, timeout: 15000 });
      check(second.status === 0 && Date.now() - t0 < 10000, `第二个实例立即退出（${Date.now() - t0} ms）`);
      const shown = await waitFor(async () => (await list()).forms.includes('BoltDL'), 5000);
      check(!!shown, '已运行的实例把主窗口调到前台');
    }

    console.log('\n== 浏览器宿主 → 界面 ==');
    {
      const host = spawn(exe, ['--native-host'], { env, stdio: ['pipe', 'pipe', 'ignore'] });
      const msg = Buffer.from(JSON.stringify({ action: 'download', url: URL_('d.bin'), dir: DL, filename: 'd.bin', confirm: false, showWindow: false }));
      const len = Buffer.alloc(4); len.writeUInt32LE(msg.length);
      host.stdin.write(Buffer.concat([len, msg]));
      const reply = await new Promise((res) => {
        let b = Buffer.alloc(0);
        host.stdout.on('data', (d) => {
          b = Buffer.concat([b, d]);
          if (b.length >= 4 && b.length >= 4 + b.readUInt32LE(0)) res(JSON.parse(b.subarray(4, 4 + b.readUInt32LE(0)).toString()));
        });
        setTimeout(() => res(null), 10000);
      });
      host.stdin.end();
      check(reply && reply.ok && reply.id, '宿主经管道把下载交给界面', JSON.stringify(reply));
      const done = reply && await waitFor(async () => (await item(reply.id))?.status === 'Complete', 30000);
      check(!!done && fileSha(path.join(DL, 'd.bin')) === DATA_SHA, '宿主投递的任务完成且 SHA 一致');
    }

    console.log('\n== 队列调度（开始队列 / 停止队列）==');
    {
      const q1 = await pipe({ action: 'add', url: URL_('q1.bin'), dir: DL, filename: 'q1.bin', confirm: false, queued: true, showWindow: false });
      const q2 = await pipe({ action: 'add', url: URL_('q2.bin'), dir: DL, filename: 'q2.bin', confirm: false, queued: true, showWindow: false });
      check(q1?.queued && q2?.queued, '任务加入主下载队列（Queued 排队状态）');
      const sq = await pipe({ action: 'startQueue', queue: '主下载队列' });
      check(sq?.ok, '触发「开始队列」');
      const qDone = await waitFor(async () => {
        const i1 = await item(q1.id), i2 = await item(q2.id);
        return i1?.status === 'Complete' && i2?.status === 'Complete';
      }, 30000);
      check(!!qDone, '队列自动并发调度并完成全部排队任务');
      check(fileSha(path.join(DL, 'q1.bin')) === DATA_SHA && fileSha(path.join(DL, 'q2.bin')) === DATA_SHA, '队列下载文件 SHA 一致');
    }

    console.log('\n== 登录态 Cookie + UserAgent + 中文附件名（模拟 QQ 邮箱）==');
    {
      // 1) RFC 5987 中文 Content-Disposition + 严格校验 Cookie & User-Agent
      const r1 = await pipe({
        action: 'add',
        url: URL_('attach/download?name=26369124637000060261.pdf&mode=rfc5987'),
        dir: DL,
        cookie: 'qm_sk=secret123; sid=ok',
        userAgent: 'ChromeTestUA/130',
        confirm: false,
        showWindow: false,
      });
      check(r1 && r1.ok && r1.id, '带 Cookie / UA 投递鉴权附件成功', JSON.stringify(r1));
      const d1 = r1 && await waitFor(async () => (await item(r1.id))?.status === 'Complete', 30000);
      const it1 = r1 && await item(r1.id);
      check(!!d1 && it1.file === '发票附件.pdf', `解析 RFC 5987 中文文件名正确（${it1 && it1.file}）`);
      check(fileSha(path.join(DL, '发票附件.pdf')) === DATA_SHA, '带 Cookie 下载真实附件内容 SHA 一致');

      // 2) 无 Content-Disposition 时从 ?name=xxx.pdf 提取兜底文件名而非 "download"
      const r2 = await pipe({
        action: 'add',
        url: URL_('attach/download?name=26369124637000060261.pdf&mode=queryonly'),
        dir: DL,
        cookie: 'qm_sk=secret123; sid=ok',
        userAgent: 'ChromeTestUA/130',
        confirm: false,
        showWindow: false,
      });
      const d2 = r2 && await waitFor(async () => (await item(r2.id))?.status === 'Complete', 30000);
      const it2 = r2 && await item(r2.id);
      check(!!d2 && it2.file === '26369124637000060261.pdf', `无 Content-Disposition 时从查询参数提取文件名（${it2 && it2.file}）`);
      check(fileSha(path.join(DL, '26369124637000060261.pdf')) === DATA_SHA, '查询参数兜底文件 SHA 一致');
    }

    console.log('\n== 删除 / 退出 ==');
    {
      const a = (await list()).items.find((i) => i.file === 'a.bin');
      await pipe({ action: 'remove', id: a.id, deleteFile: true });
      await sleep(1500);
      check(!(await item(a.id)) && !fs.existsSync(path.join(DL, 'a.bin')), '删除任务并同时删除文件');
      const saved = JSON.parse(fs.readFileSync(path.join(env.BOLTDL_DATA, 'downloads.json'), 'utf8'));
      check(saved.length === 7 && saved.every((i) => i.Status === 3), `任务列表已持久化（${saved.length} 项，均为完成）`);
      check(saved.every((i) => !i.Cookie), '完成后 downloads.json 不再明文留存 Cookie');
      await pipe({ action: 'quit' });
      const exited = await waitFor(() => guiExited, 8000);
      check(!!exited, '「退出」后进程结束');
    }
  } finally {
    if (!guiExited) spawnSync('taskkill', ['/PID', String(gui.pid), '/T', '/F']);
    server.close();
  }

  console.log(`\n结果: ${pass} 通过, ${fail} 失败`);
  if (fail === 0) fs.rmSync(WORK, { recursive: true, force: true });
  process.exit(fail ? 1 : 0);
})();

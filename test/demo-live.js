// 可见浏览器实机演示：加载扩展 → 打开嗅探测试站 → 读候选 → 经扩展真实路径投递下载 → 校验 SHA
//
// 前置：Chrome 已用 --remote-debugging-port=9333 --enable-unsafe-extension-debugging 启动（独立 profile），
//       嗅探测试站已在 http://127.0.0.1:18095 运行。
// 用法: node demo-live.js <extensionDir> <downloadDir> <mediaFile>
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

const [extDir, dlDir, mediaFile] = process.argv.slice(2);
const CDP = 'http://127.0.0.1:9333';
const LAB = 'http://127.0.0.1:18095';
const EXT_ID = 'hfcpmbdpkapfanmmcdlbablfjfikamfi';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const sha = (f) => crypto.createHash('sha256').update(fs.readFileSync(f)).digest('hex');

function connect(wsUrl) {
  const ws = new WebSocket(wsUrl);
  const pending = new Map();
  let id = 0;
  ws.onmessage = (ev) => {
    const m = JSON.parse(ev.data);
    if (m.id && pending.has(m.id)) {
      const { ok, bad } = pending.get(m.id);
      pending.delete(m.id);
      m.error ? bad(new Error(m.error.message)) : ok(m.result);
    }
  };
  const call = (method, params = {}) => new Promise((ok, bad) => {
    const i = ++id; pending.set(i, { ok, bad }); ws.send(JSON.stringify({ id: i, method, params }));
  });
  return new Promise((r, j) => { ws.onopen = () => r({ ws, call }); ws.onerror = () => j(new Error('CDP 连接失败')); });
}

async function swEval(expr) {
  const list = await (await fetch(CDP + '/json/list')).json();
  const sw = list.find((t) => t.type === 'service_worker' && t.url.includes(EXT_ID));
  if (!sw) throw new Error('扩展 service worker 未找到');
  const { ws, call } = await connect(sw.webSocketDebuggerUrl);
  const r = await call('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true, userGesture: true });
  ws.close();
  if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text);
  return r.result.value;
}

(async () => {
  const ver = await (await fetch(CDP + '/json/version')).json();
  console.log(`[1] 浏览器: ${ver.Browser}`);
  const browser = await connect(ver.webSocketDebuggerUrl);

  const loaded = await browser.call('Extensions.loadUnpacked', { path: extDir });
  console.log(`[2] 扩展已加载: id=${loaded.id} ${loaded.id === EXT_ID ? '(与宿主清单一致)' : '(ID 不符!)'}`);
  await sleep(1500);

  // 演示要看得见进度窗口；自动接管/自动下流关掉，避免意外下载
  await swEval(`chrome.storage.local.set({showWindow:true, autoTake:false, autoStream:false}).then(()=>1)`);

  const ping = await swEval(`new Promise(r=>chrome.runtime.sendNativeMessage('com.boltdl.host',{action:'ping'},x=>r(x||chrome.runtime.lastError?.message)))`);
  console.log(`[3] 宿主应答: ${JSON.stringify(ping)}`);

  const { targetId } = await browser.call('Target.createTarget', { url: LAB + '/' });
  console.log(`[4] 已打开测试页 ${LAB}/`);
  await sleep(4000);

  const tabs = await swEval(`chrome.tabs.query({url:'${LAB}/*'}).then(t=>t.map(x=>x.id))`);
  const tabId = tabs[0];
  const items = await swEval(`loadCandidates(${tabId})`);
  const badge = await swEval(`chrome.action.getBadgeText({tabId:${tabId}})`);
  console.log(`[5] 嗅探到 ${items.length} 个候选，工具栏角标 = "${badge}"`);
  for (const it of items) console.log(`      [${it.via}] ${it.kind.padEnd(6)} ${it.url}`);

  fs.mkdirSync(dlDir, { recursive: true });
  const video = items.find((x) => x.url.endsWith('/videos/demo.mp4'));
  const stream = items.find((x) => x.kind === 'stream');

  // 走 background.js 的 submit()——popup「下载」按钮用的就是它
  // 限速 40 MB/s 只是为了让进度窗口停留得够久、看得清
  const r1 = await swEval(`submit(${JSON.stringify(video.url)}, ${JSON.stringify(LAB + '/')}, {dir:${JSON.stringify(dlDir)}, limitKBps:40960, confirm:false})`);
  console.log(`[6] 投递视频文件 → ${JSON.stringify(r1)}（应弹出进度窗口）`);

  const r2 = await swEval(`submit(${JSON.stringify(stream.url)}, ${JSON.stringify(LAB + '/')}, {dir:${JSON.stringify(dlDir)}, confirm:false})`);
  console.log(`[7] 投递 HLS 清单 → ${JSON.stringify(r2)}`);

  // 等下载完成：状态文件消失且文件可独占打开
  const mp4 = path.join(dlDir, 'demo.mp4');
  for (let i = 0; i < 120; i++) {
    await sleep(1000);
    if (fs.existsSync(mp4) && !fs.existsSync(mp4 + '.boltdlstate')) {
      try { fs.closeSync(fs.openSync(mp4, 'r+')); break; } catch { }
    }
  }
  const okMp4 = fs.existsSync(mp4) && sha(mp4) === sha(mediaFile);
  console.log(`[8] demo.mp4: ${fs.existsSync(mp4) ? (fs.statSync(mp4).size / 1048576).toFixed(0) + ' MB' : '不存在'}，SHA ${okMp4 ? '与源文件一致 ✔' : '不一致 ✘'}`);

  const ts = fs.readdirSync(dlDir).filter((f) => f.endsWith('.ts'));
  console.log(`[9] HLS 合并产物: ${ts.map((f) => `${f} (${fs.statSync(path.join(dlDir, f)).size} B)`).join(', ') || '无'}`);

  await browser.call('Target.activateTarget', { targetId });
  browser.ws.close();
  console.log(okMp4 && ts.length ? '\n[RESULT] 实机演示通过' : '\n[RESULT] 有失败项');
  process.exit(okMp4 && ts.length ? 0 : 1);
})().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

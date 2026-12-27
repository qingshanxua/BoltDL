// 在真实扩展 service worker 里执行内置测试场景。
// 之所以把场景写进脚本而不是命令行传表达式：Windows PowerShell 传给原生进程时
// 会剥掉内层双引号，导致 JS 变成裸标识符（实测报 "com is not defined"）。
//
// 用法:
//   node cdp-extension-scenario.js <extId> ping
//   node cdp-extension-scenario.js <extId> download <url> <dir> <filename>
//   node cdp-extension-scenario.js <extId> action        （模拟工具栏点击路径）
const [extId, mode, ...rest] = process.argv.slice(2);
const endpoint = 'http://127.0.0.1:9333';

if (!extId || !mode) {
  console.error('usage: node cdp-extension-scenario.js <extId> <ping|download|action> [...]');
  process.exit(2);
}

function buildExpression() {
  if (mode === 'ping') {
    return `new Promise((res) => {
      chrome.runtime.sendNativeMessage('com.boltdl.host', {action:'ping'}, (r) => {
        res({ ok: !!(r && r.ok), reply: r || null,
              lastError: chrome.runtime.lastError ? chrome.runtime.lastError.message : null });
      });
    })`;
  }

  if (mode === 'download') {
    const [url, dir, filename] = rest;
    const payload = JSON.stringify({
      action: 'download', url, dir, filename, connections: 8,
      referer: 'http://chrome.test/page',
      // 自检：跳过「下载文件信息」确认、不弹窗、不写入用户的任务列表
      confirm: false, showWindow: false, temp: true,
    });
    return `new Promise((res) => {
      chrome.runtime.sendNativeMessage('com.boltdl.host', ${payload}, (r) => {
        res({ ok: !!(r && r.ok), reply: r || null,
              lastError: chrome.runtime.lastError ? chrome.runtime.lastError.message : null });
      });
    })`;
  }

  if (mode === 'action') {
    // 走 background.js 自己的 submit 路径：模拟一次 toolbar 点击会做的事
    return `new Promise((res) => {
      chrome.tabs.query({active:true, currentWindow:true}, (tabs) => {
        const t = tabs && tabs[0];
        chrome.runtime.sendNativeMessage('com.boltdl.host',
          { action:'download', url: (t && t.url) || 'http://127.0.0.1:18080/sample.bin',
            referer: (t && t.url) || undefined },
          (r) => res({ tab: t ? t.url : null, reply: r || null,
                       lastError: chrome.runtime.lastError ? chrome.runtime.lastError.message : null }));
      });
    })`;
  }

  throw new Error('unknown mode: ' + mode);
}

async function main() {
  const list = await (await fetch(endpoint + '/json/list')).json();
  const target = list.find((t) => t.type === 'service_worker' && t.url.includes(extId));
  if (!target) {
    console.error('找不到扩展 service worker。targets:');
    list.forEach((t) => console.error(`  ${t.type} ${t.url}`));
    process.exit(1);
  }

  const ws = new WebSocket(target.webSocketDebuggerUrl);
  const pending = new Map();
  let nextId = 1;
  const call = (method, params) =>
    new Promise((resolve, reject) => {
      const id = nextId++;
      pending.set(id, { resolve, reject });
      ws.send(JSON.stringify({ id, method, params: params || {} }));
    });

  await new Promise((res, rej) => { ws.onopen = res; ws.onerror = () => rej(new Error('ws 连接失败')); });
  ws.onmessage = (ev) => {
    let m; try { m = JSON.parse(ev.data); } catch { return; }
    if (m.id && pending.has(m.id)) {
      const { resolve, reject } = pending.get(m.id);
      pending.delete(m.id);
      if (m.error) reject(new Error(`${m.error.code}: ${m.error.message}`));
      else resolve(m.result);
    }
  };

  await call('Runtime.enable');
  const r = await call('Runtime.evaluate', {
    expression: buildExpression(),
    awaitPromise: true,
    returnByValue: true,
    userGesture: true,
  });

  if (r.exceptionDetails) {
    console.error('[EXCEPTION]', r.exceptionDetails.text,
      JSON.stringify(r.exceptionDetails.exception && r.exceptionDetails.exception.description));
    ws.close();
    process.exit(1);
  }

  console.log('[RESULT]', JSON.stringify(r.result && r.result.value, null, 2));
  ws.close();
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

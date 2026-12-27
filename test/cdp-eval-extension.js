// 在真实扩展的 service worker 上下文里执行表达式（默认 awaitPromise）。
// 用于验证 chrome.runtime.sendNativeMessage 真的能拉起 Native Messaging 宿主。
const extId = process.argv[2];
const expr = process.argv[3];
const endpoint = process.argv[4] || 'http://127.0.0.1:9333';

if (!extId || !expr) {
  console.error('usage: node cdp-eval-extension.js <extensionId> <expression> [endpoint]');
  process.exit(2);
}

async function main() {
  const list = await (await fetch(endpoint + '/json/list')).json();
  const target = list.find(
    (t) => t.type === 'service_worker' && t.url.includes(extId)
  );
  if (!target) {
    console.error('找不到该扩展的 service worker target。当前 targets:');
    list.forEach((t) => console.error(`  ${t.type} ${t.url}`));
    process.exit(1);
  }
  console.log('target:', target.url);

  const ws = new WebSocket(target.webSocketDebuggerUrl);
  const pending = new Map();
  let nextId = 1;

  const call = (method, params) =>
    new Promise((resolve, reject) => {
      const id = nextId++;
      pending.set(id, { resolve, reject });
      ws.send(JSON.stringify({ id, method, params: params || {} }));
    });

  await new Promise((res, rej) => {
    ws.onopen = res;
    ws.onerror = () => rej(new Error('无法连接 service worker'));
  });

  ws.onmessage = (ev) => {
    let m;
    try { m = JSON.parse(ev.data); } catch { return; }
    if (m.id && pending.has(m.id)) {
      const { resolve, reject } = pending.get(m.id);
      pending.delete(m.id);
      if (m.error) reject(new Error(`${m.error.code}: ${m.error.message}`));
      else resolve(m.result);
    }
  };

  await call('Runtime.enable');

  const r = await call('Runtime.evaluate', {
    expression: expr,
    awaitPromise: true,
    returnByValue: true,
    userGesture: true,
  });

  if (r.exceptionDetails) {
    console.log('[EXCEPTION]', JSON.stringify(r.exceptionDetails, null, 2));
    ws.close();
    process.exit(1);
  }

  console.log('[RESULT]', JSON.stringify(r.result && r.result.value, null, 2));
  ws.close();
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

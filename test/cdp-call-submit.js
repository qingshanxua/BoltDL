// 直接调用 background.js 里的 submit()，验证工具栏点击/右键菜单的公共代码路径。
// MV3 service worker 是普通脚本，函数声明在全局作用域，因此可直接求值。
const extId = process.argv[2];
const url = process.argv[3];
const endpoint = 'http://127.0.0.1:9333';

if (!extId || !url) {
  console.error('usage: node cdp-call-submit.js <extId> <url>');
  process.exit(2);
}

async function main() {
  const list = await (await fetch(endpoint + '/json/list')).json();
  const t = list.find((x) => x.type === 'service_worker' && x.url.includes(extId));
  if (!t) { console.error('service worker 不在，先 reload 扩展'); process.exit(1); }

  const ws = new WebSocket(t.webSocketDebuggerUrl);
  const pending = new Map();
  let id = 1;
  const call = (m, p) => new Promise((res, rej) => {
    pending.set(id, { res, rej });
    ws.send(JSON.stringify({ id: id++, method: m, params: p || {} }));
  });

  await new Promise((r, j) => { ws.onopen = r; ws.onerror = () => j(new Error('ws fail')); });
  ws.onmessage = (ev) => {
    const m = JSON.parse(ev.data);
    if (m.id && pending.has(m.id)) {
      const { res, rej } = pending.get(m.id);
      pending.delete(m.id);
      m.error ? rej(new Error(m.error.message)) : res(m.result);
    }
  };

  await call('Runtime.enable');

  // 确认 submit 确实存在（否则说明脚本结构变了）
  const probe = await call('Runtime.evaluate', {
    expression: 'typeof submit', returnByValue: true,
  });
  console.log('typeof submit =', probe.result.value);
  if (probe.result.value !== 'function') {
    console.error('background.js 里没有全局 submit()，测试前提不成立');
    process.exit(1);
  }

  const r = await call('Runtime.evaluate', {
    expression: `submit(${JSON.stringify(url)}, 'http://chrome.test/page').then(v => ({returned: v}))`,
    awaitPromise: true, returnByValue: true, userGesture: true,
  });

  if (r.exceptionDetails) {
    console.error('[EXCEPTION]', r.exceptionDetails.text,
      r.exceptionDetails.exception && r.exceptionDetails.exception.description);
    process.exit(1);
  }
  console.log('[RESULT]', JSON.stringify(r.result.value));
  ws.close();
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

// 通过 CDP 的 Extensions 域把未打包扩展真实装入 Chrome。
// Chrome 137+ 移除了 --load-extension 开关，程序化加载只剩这条路
// （配合 --enable-unsafe-extension-debugging）。
const extPath = process.argv[2];
const endpoint = process.argv[3] || 'http://127.0.0.1:9333';

if (!extPath) {
  console.error('usage: node cdp-load-extension.js <absolute-extension-dir> [http://127.0.0.1:9333]');
  process.exit(2);
}

async function main() {
  const ver = await (await fetch(endpoint + '/json/version')).json();
  const wsUrl = ver.webSocketDebuggerUrl;
  console.log('browser ws:', wsUrl);

  const ws = new WebSocket(wsUrl);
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
    ws.onerror = () => rej(new Error('无法连接 CDP'));
  });

  ws.onmessage = (ev) => {
    let msg;
    try { msg = JSON.parse(ev.data); } catch { return; }
    if (msg.id && pending.has(msg.id)) {
      const { resolve, reject } = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) reject(new Error(`${msg.error.code}: ${msg.error.message}`));
      else resolve(msg.result);
    }
  };

  // 看看域名下有什么
  try {
    const schema = await call('Schema.getDomains');
    const has = (schema.domains || []).some((d) => d.name === 'Extensions');
    console.log('Extensions domain available:', has);
  } catch (e) {
    console.log('Schema.getDomains 失败:', e.message);
  }

  try {
    const r = await call('Extensions.loadUnpacked', { path: extPath });
    console.log('[OK] loadUnpacked ->', JSON.stringify(r));
  } catch (e) {
    console.log('[FAIL] loadUnpacked:', e.message);
    // 退一步试试带 enable
    try {
      await call('Extensions.enable');
      const r2 = await call('Extensions.loadUnpacked', { path: extPath });
      console.log('[OK] after enable ->', JSON.stringify(r2));
    } catch (e2) {
      console.log('[FAIL] 仍然失败:', e2.message);
      ws.close();
      process.exit(1);
    }
  }

  // 等 service worker 起来
  await new Promise((r) => setTimeout(r, 2000));
  const list = await (await fetch(endpoint + '/json/list')).json();
  console.log('--- targets ---');
  for (const t of list) {
    console.log(`  ${t.type.padEnd(14)} ${t.url}`);
  }
  ws.close();
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

// 验证嗅探：加载扩展 -> 打开 sniff lab -> 读候选与角标。
const extDir = process.argv[2];
const labUrl = process.argv[3] || 'http://127.0.0.1:18090/';
const endpoint = 'http://127.0.0.1:9333';

async function cdp(ws, method, params) {
  return new Promise((resolve, reject) => {
    const id = Math.floor(Math.random() * 1e9);
    const onMsg = (ev) => {
      let m; try { m = JSON.parse(ev.data); } catch { return; }
      if (m.id === id) {
        ws.removeEventListener('message', onMsg);
        m.error ? reject(new Error(m.error.message)) : resolve(m.result);
      }
    };
    ws.addEventListener('message', onMsg);
    ws.send(JSON.stringify({ id, method, params: params || {} }));
  });
}

function connect(url) {
  return new Promise((res, rej) => {
    const ws = new WebSocket(url);
    ws.onopen = () => res(ws);
    ws.onerror = () => rej(new Error('ws fail: ' + url));
  });
}

async function main() {
  // 1) 用浏览器级 CDP 加载扩展
  const ver = await (await fetch(endpoint + '/json/version')).json();
  const bws = await connect(ver.webSocketDebuggerUrl);
  const loaded = await cdp(bws, 'Extensions.loadUnpacked', { path: extDir });
  console.log('[1] 扩展加载:', JSON.stringify(loaded));
  bws.close();
  const extId = loaded.id;

  await new Promise((r) => setTimeout(r, 1500));

  // 2) 打开测试页
  const list0 = await (await fetch(endpoint + '/json/list')).json();
  const blank = list0.find((t) => t.type === 'page');
  if (!blank) throw new Error('没有可用的 page target');

  const pws = await connect(blank.webSocketDebuggerUrl);
  await cdp(pws, 'Page.enable');
  await cdp(pws, 'Page.navigate', { url: labUrl });
  await new Promise((r) => setTimeout(r, 3500));   // 等 content script 扫描 + 上报

  // 3) 直接问 background：当前 tab 的候选
  const swList = await (await fetch(endpoint + '/json/list')).json();
  const sw = swList.find((t) => t.type === 'service_worker' && t.url.includes(extId));
  if (!sw) throw new Error('service worker 未启动');

  const sws = await connect(sw.webSocketDebuggerUrl);
  await cdp(sws, 'Runtime.enable');

  const evalInSw = async (expr) => {
    const r = await cdp(sws, 'Runtime.evaluate', {
      expression: expr, awaitPromise: true, returnByValue: true,
    });
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.text);
    return r.result && r.result.value;
  };

  const tabId = await evalInSw(
    'chrome.tabs.query({active:true,currentWindow:true}).then(t=>t[0]&&t[0].id)');
  console.log('[3] active tabId =', tabId);

  // 直接读 storage.session 里保存的候选
  const raw = await evalInSw(
    `chrome.storage.session.get('cand:${tabId}').then(o=>o['cand:${tabId}']||[])`);
  console.log('[4] 候选数量 =', Array.isArray(raw) ? raw.length : 'n/a');
  if (Array.isArray(raw)) {
    for (const it of raw) {
      console.log(`     - [${it.via}] ${it.kind.padEnd(6)} ${(it.size||0)}B ${it.url}`);
    }
  }

  const badge = await evalInSw(
    `chrome.action.getBadgeText({tabId:${tabId}})`);
  console.log('[5] 角标 =', JSON.stringify(badge));

  // 分片应当被忽略，且不出现在候选里
  const ignored = await evalInSw(
    `chrome.storage.session.get('ignored:${tabId}').then(o=>o['ignored:${tabId}']||0)`);
  const segInList = Array.isArray(raw) && raw.some((x) => /\.(m4s|ts)(\?|#|$)/i.test(x.url));
  console.log('[5b] 被忽略的分片数 =', ignored, ' 候选中含分片 =', segInList);

  // 4) 打开 popup 页面截图（popup 作为普通页面打开也能渲染）
  const popList = await (await fetch(
    `${endpoint}/json/new?chrome-extension://${extId}/popup.html`, { method: 'PUT' })).json();
  await new Promise((r) => setTimeout(r, 1500));
  console.log('[6] popup target =', popList.id);

  sws.close();
  pws.close();

  const okCount = Array.isArray(raw) ? raw.length : 0;
  const passSegment = !segInList && ignored >= 2;
  console.log(okCount >= 3 && passSegment
    ? `\n[RESULT] 嗅探可用，发现 ${okCount} 个候选；忽略 ${ignored} 个分片且未污染候选`
    : `\n[RESULT] 异常：候选=${okCount} ignored=${ignored} 含分片=${segInList}`);
  process.exit(okCount >= 3 && passSegment ? 0 : 1);
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

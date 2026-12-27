// 真实场景验证：加载扩展 -> 打开 /real-hls（hls.js + 远程真流）->
// 看扩展能否嗅到远程 m3u8，以及自动下载开关是否触发。
const extId = 'hfcpmbdpkapfanmmcdlbablfjfikamfi';
const extDir = process.argv[2];
const labUrl = process.argv[3] || 'http://127.0.0.1:18090/real-hls';
const endpoint = 'http://127.0.0.1:9333';
const waitMs = Number(process.argv[4] || 12000);

const cdp = (ws, method, params) => new Promise((resolve, reject) => {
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

const connect = (url) => new Promise((res, rej) => {
  const ws = new WebSocket(url);
  ws.onopen = () => res(ws);
  ws.onerror = () => rej(new Error('ws fail ' + url));
});

async function main() {
  // 1) 载入扩展
  const ver = await (await fetch(endpoint + '/json/version')).json();
  const bws = await connect(ver.webSocketDebuggerUrl);
  const loaded = await cdp(bws, 'Extensions.loadUnpacked', { path: extDir });
  console.log('[1] extension:', loaded.id);
  bws.close();
  await new Promise((r) => setTimeout(r, 1200));

  // 2) 打开真实 HLS 页面
  const list0 = await (await fetch(endpoint + '/json/list')).json();
  const page = list0.find((t) => t.type === 'page');
  const pws = await connect(page.webSocketDebuggerUrl);
  await cdp(pws, 'Page.enable');
  await cdp(pws, 'Runtime.enable');
  await cdp(pws, 'Page.navigate', { url: labUrl });
  console.log('[2] navigated to', labUrl);

  // 观察页面控制台，看 hls.js 是否真的在工作
  pws.addEventListener('message', (ev) => {
    let m; try { m = JSON.parse(ev.data); } catch { return; }
    if (m.method === 'Runtime.consoleAPICalled') {
      const txt = (m.params.args || []).map((a) => a.value || a.description || '').join(' ');
      if (txt) console.log('   [page]', String(txt).slice(0, 160));
    }
  });

  console.log(`[3] waiting ${waitMs}ms for player to fetch manifests…`);
  await new Promise((r) => setTimeout(r, waitMs));

  // 3) 问后台候选
  const list1 = await (await fetch(endpoint + '/json/list')).json();
  const sw = list1.find((t) => t.type === 'service_worker' && t.url.includes(extId));
  if (!sw) { console.error('service worker 不在'); process.exit(1); }
  const sws = await connect(sw.webSocketDebuggerUrl);
  await cdp(sws, 'Runtime.enable');

  const evalIn = async (expr) => {
    const r = await cdp(sws, 'Runtime.evaluate', {
      expression: expr, awaitPromise: true, returnByValue: true,
    });
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.text);
    return r.result && r.result.value;
  };

  const tabId = await evalIn('chrome.tabs.query({active:true,currentWindow:true}).then(t=>t[0]&&t[0].id)');
  const items = await evalIn(`chrome.storage.session.get('cand:${tabId}').then(o=>o['cand:${tabId}']||[])`);
  const ignored = await evalIn(`chrome.storage.session.get('ignored:${tabId}').then(o=>o['ignored:${tabId}']||0)`);

  console.log('[4] tabId =', tabId, ' 候选 =', items.length, ' 忽略分片 =', ignored);
  for (const it of items) {
    console.log(`     - [${it.via}] ${it.kind.padEnd(6)} ${it.url.slice(0, 110)}`);
  }

  const gotMaster = items.some((x) => /m3u8/i.test(x.url) && /x36xhzz/.test(x.url));
  const gotAnyM3u8 = items.some((x) => /\.m3u8/i.test(x.url));

  console.log('');
  if (gotMaster) console.log('[RESULT] 抓到真实的远程 master.m3u8（与 X 同一种加载方式）');
  else if (gotAnyM3u8) console.log('[RESULT] 抓到某个 m3u8，但不是主清单');
  else console.log('[RESULT] 没有抓到任何 m3u8 —— 嗅探在真实场景下失效');

  sws.close(); pws.close();
  process.exit(gotAnyM3u8 ? 0 : 1);
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

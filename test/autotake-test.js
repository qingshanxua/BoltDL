// 验证「自动接管浏览器下载」：开开关 -> 触发一次浏览器下载 -> 应被取消并转交 boltdl。
const extId = process.argv[2];
const target = process.argv[3] || 'http://127.0.0.1:18090/videos/demo.mp4';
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
    ws.onerror = () => rej(new Error('ws fail'));
  });
}

async function main() {
  const list = await (await fetch(endpoint + '/json/list')).json();
  const sw = list.find((t) => t.type === 'service_worker' && t.url.includes(extId));
  if (!sw) throw new Error('service worker 不在（先 loadUnpacked）');

  const ws = await connect(sw.webSocketDebuggerUrl);
  await cdp(ws, 'Runtime.enable');

  const evalIn = async (expr) => {
    const r = await cdp(ws, 'Runtime.evaluate', {
      expression: expr, awaitPromise: true, returnByValue: true,
    });
    if (r.exceptionDetails) {
      throw new Error(r.exceptionDetails.exception
        ? r.exceptionDetails.exception.description
        : r.exceptionDetails.text);
    }
    return r.result && r.result.value;
  };

  // 1) 打开开关
  await evalIn(`chrome.storage.local.set({autoTake:true}).then(()=>true)`);
  const flag = await evalIn(`chrome.storage.local.get('autoTake').then(o=>o.autoTake)`);
  console.log('[1] autoTake =', flag);

  // 2) 清空下载记录，便于判定
  await evalIn(`chrome.downloads.erase({}).then(()=>true)`);

  // 3) 触发一次浏览器下载
  const dlId = await evalIn(
    `new Promise(res=>{chrome.downloads.download({url:${JSON.stringify(target)}},id=>res(id===undefined?null:id));})`);
  console.log('[2] 触发的浏览器下载 id =', dlId);

  // 4) 等接管逻辑跑完
  await new Promise((r) => setTimeout(r, 3000));

  const remaining = await evalIn(
    `chrome.downloads.search({}).then(l=>l.map(x=>({id:x.id,state:x.state,url:x.url})))`);
  console.log('[3] 浏览器下载记录剩余 =', JSON.stringify(remaining));

  const tookOver = Array.isArray(remaining) && remaining.length === 0;
  console.log(tookOver
    ? '[RESULT] 浏览器下载已被取消并清出列表（接管生效）'
    : '[RESULT] 接管未生效，记录仍在');

  ws.close();
  process.exit(tookOver ? 0 : 1);
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });

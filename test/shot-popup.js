// 用真实候选渲染 popup 并截图（popup 打开时 active tab 是它自己，
// 所以这里显式取 sniff lab 那个 tab 的候选喂给渲染函数）。
const extId = process.argv[2];
const outPath = process.argv[3] || 'popup.png';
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

const connect = (url) => new Promise((res, rej) => {
  const ws = new WebSocket(url);
  ws.onopen = () => res(ws);
  ws.onerror = () => rej(new Error('ws fail'));
});

async function main() {
  const list = await (await fetch(endpoint + '/json/list')).json();
  const pop = list.find((t) => t.url && t.url.includes(extId + '/popup.html'));
  if (!pop) throw new Error('popup target 不在（先打开 popup.html）');

  const ws = await connect(pop.webSocketDebuggerUrl);
  await cdp(ws, 'Runtime.enable');

  const evalIn = async (expr) => {
    const r = await cdp(ws, 'Runtime.evaluate', {
      expression: expr, awaitPromise: true, returnByValue: true,
    });
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.text);
    return r.result && r.result.value;
  };

  // 找到 sniff lab 的 tab，把它的候选灌进 popup 渲染
  const info = await evalIn(`
    chrome.tabs.query({}).then(async (tabs) => {
      const t = tabs.find(x => x.url && x.url.includes('18090'));
      if (!t) return { found: false };
      const r = await chrome.runtime.sendMessage({ type:'boltdl-state', tabId: t.id });
      const items = (r && r.items) || [];
      window.__boltdl.items = items;
      window.__boltdl.render();
      return { found: true, tabId: t.id, count: items.length };
    })
  `);
  console.log('[candidates]', JSON.stringify(info));

  await new Promise((r) => setTimeout(r, 700));
  const shot = await cdp(ws, 'Page.captureScreenshot', { format: 'png' });
  require('fs').writeFileSync(outPath, Buffer.from(shot.data, 'base64'));
  console.log('saved', outPath);

  const txt = await evalIn(`document.body.innerText.replace(/\\n{2,}/g,'\\n').slice(0,900)`);
  console.log('--- popup text ---');
  console.log(txt);

  ws.close();
  process.exit(info && info.count > 0 ? 0 : 1);
}

main().catch((e) => { console.error('fatal:', e.message); process.exit(1); });
